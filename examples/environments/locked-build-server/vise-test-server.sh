#!/usr/bin/env bash
# The build machine's half of vise-remote-tests.ps1: the forced command of the key the agent's runs use, so the key
# can do nothing but this. In ~/.ssh/authorized_keys of the build user:
#   command="/home/builder/vise-test-server.sh",no-port-forwarding,no-pty,no-agent-forwarding,no-X11-forwarding ssh-ed25519 AAAA... vise
#
# Commands (the whole line, checked word by word):
#   tips                                  commits the machine has, so the client sends a thin bundle
#   run <work tree> <commit> [name ...]   a bundle on standard input; checks the commit out in the session's own work
#                                         tree and runs VISE_TEST with the names; its exit code is the run's
#   results <work tree>                   the JUnit files of the last run, as a tar on standard output
#
# Settings, in the environment or in ~/.vise-test-server.conf (VISE_TEST_SERVER_CONF names another file):
#   VISE_REPO  a bare clone of the project; keep it fetched from the project's remote (a cron job), so the commits the
#              work starts from are here and bundles stay small
#   VISE_WORK  where the sessions' work trees live; a tree stays between runs, so builds are incremental
#   VISE_TEST  the test command, run in the work tree with the names after it and VISE_RESULTS set to the folder its
#              JUnit files go to; it maps the names to the runner's filter (see run-tests.sh)
set -euo pipefail
conf="${VISE_TEST_SERVER_CONF:-$HOME/.vise-test-server.conf}"
if [ -f "$conf" ]; then
  # shellcheck source=/dev/null
  . "$conf"
fi
: "${VISE_REPO:?VISE_REPO is not set}" "${VISE_WORK:?VISE_WORK is not set}" "${VISE_TEST:?VISE_TEST is not set}"

line="${SSH_ORIGINAL_COMMAND:-$*}"
read -r -a words <<< "$line"

fail() { echo "$1" >&2; exit 2; }
trap 'echo "vise-test-server: failed at line $LINENO: $BASH_COMMAND" >&2' ERR
# A work tree as the client names it, and test names as Vise lets them through (no spaces, quotes or shell characters).
tree_ok() { [[ "$1" =~ ^vise-[a-z0-9-]{1,54}$ ]]; }
name_ok() { [[ "$1" =~ ^[A-Za-z0-9_][A-Za-z0-9_.:/=,*+@#~-]{0,299}$ ]]; }

case "${words[0]:-}" in
  tips)
    git -C "$VISE_REPO" for-each-ref --format='%(objectname)' refs/heads refs/vise
    ;;
  run)
    ws="${words[1]:-}"
    head="${words[2]:-}"
    tree_ok "$ws" || fail "bad work tree name"
    [[ "$head" =~ ^[0-9a-f]{40}$ ]] || fail "bad commit"
    names=("${words[@]:3}")
    for name in "${names[@]}"; do
      name_ok "$name" || fail "bad test name: $name"
    done

    # The last run's results go first: a run that fails before its tests must not hand back old ones.
    tree="$VISE_WORK/$ws"
    results="$tree/.vise-results"
    rm -rf "$results"

    bundle="$(mktemp)"
    trap 'rm -f "$bundle"' EXIT
    cat > "$bundle"
    # An empty bundle: the machine has the commit already. Each run's commit stands on the base, not on the last run's:
    # the session's ref is moved, not fast-forwarded.
    if [ -s "$bundle" ]; then
      git -C "$VISE_REPO" fetch --quiet "$bundle" "+refs/vise/run:refs/vise/$ws"
    fi

    if [ -d "$tree" ]; then
      # Untracked files of the last run go; ignored build output stays, so the build is incremental.
      git -C "$tree" checkout --quiet --force --detach "$head"
      git -C "$tree" clean -fdq
    else
      mkdir -p "$VISE_WORK"
      git -C "$VISE_REPO" worktree add --quiet --detach "$tree" "$head"
    fi

    mkdir -p "$results"
    cd "$tree"
    rm -f "$bundle"
    # The test command takes the shell's place, so its exit code is the run's. VISE_TEST is a command line of the
    # machine's owner: split into words on purpose.
    # shellcheck disable=SC2086
    VISE_RESULTS="$results" exec $VISE_TEST "${names[@]}"
    ;;
  results)
    ws="${words[1]:-}"
    tree_ok "$ws" || fail "bad work tree name"
    tar -C "$VISE_WORK/$ws/.vise-results" -cf - .
    ;;
  *)
    fail "this key runs: tips | run <work tree> <commit> [name ...] | results <work tree>"
    ;;
esac
