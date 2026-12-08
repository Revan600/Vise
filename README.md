<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/vise-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/vise-light.svg">
  <img alt="Vise" src="docs/assets/vise-light.svg" height="44">
</picture>

A harness for coding agents that work through tools, not a shell. A model gets a brief, reads and edits the project
through Vise's tools in a private overlay over the working tree, and finishes only when the project's gates pass:
build and tests, checks on changed tests, do-not-touch rules, and an independent blind review by another model. Finished
work is published cleanly as a branch in your version control; your working tree is never touched.

One self-contained Native AOT binary (the only system requirement is your version control — currently `git`; no .NET runtime, Python, LSP or ctags).

## Why?

Most agent tooling tries to make models reliable with prompts, rules, and skills. That works until a session gets long
or you run a fast, cheap model: models skip the full test suite, weaken a failing assertion, touch code they were told to
leave alone, or pollute your working tree — because a prompt can only *ask*.

Vise is a runtime harness, not a collection of prompts or skills. Its guarantees are enforced outside the model and
cannot be replicated by instructions alone:

- **No shell to escape through** — the model only sees structured tools (code index, targeted reads/edits, `run_tests`,
  and explicit project tools). It cannot run arbitrary commands, touch VCS state, or bypass build and test configuration.
- **Zero-touch parallel isolation** — every session edits a private overlay over your workspace. You can run several
  agents in parallel on the same repository without worktrees, copies, or touching uncommitted files, and publish only
  finished work to a branch.
- **Mechanical done gates** — a model cannot simply declare itself done. Vise refuses completion until the full test
  suite passes, changed tests pass assertion/skip checks, `Do not touch` rules hold against the diff and code index, and
  an independent blind reviewer approves.
- **True blind review** — the reviewer runs on another model with the brief and author's report physically hidden from
  its filesystem and context, must open every changed file, and must answer a mechanically generated fact pack (removed
  conditions, untouched callers, twin call sites, changed test expectations).
- **Protocol-level cost, cache, and resilience control** — brief preloading, window trimming and structured compaction
  backed by a harness state ledger, sticky upstream routing to preserve prompt caches, and multi-provider pooling with
  concurrency seats, rate limits, and automatic failover.

## Install

```bash
npm install -g vise-cli
```

Or run without installing globally:

```bash
npx vise-cli --help
```

The optional local monitoring panel is a separate package (runs in the background):

```bash
npx vise-dashboard start
npx vise-dashboard status
npx vise-dashboard stop
```

To build from source instead, see [docs/building.md](docs/building.md).

## Quick start

`vise init` is non-interactive and machine-readable (`--json`), so both humans and coding agents can configure and verify
a repository without hand-editing JSON:

```bash
cd my-project
vise init --json                                        # create .vise/, inspect readiness and detected stack
vise init --preset dotnet                               # or: node, python, rust, go, or --apply - (stdin JSON)
echo "$OPENROUTER_API_KEY" | vise init provider \
  --name my-model --api openAi \
  --url https://openrouter.ai/api/v1/chat/completions \
  --model deepseek/deepseek-chat --thinking openRouter --key-stdin
vise init --check --check-tests --json                  # verify config, keys, build and tests for $0
```

Print the built-in JSON Schemas anytime with `vise init --schema project` or `vise init --schema providers`.

Then run a task, review the result, and publish it to a branch:

```bash
vise run --zone fix-total --brief brief.md --provider my-model
vise review --zone fix-total --provider reviewer-model   # optional standalone or re-review
vise publish --zone fix-total --branch fix-total
```

A run prints `VISE STATUS: ok|blocked|fail|unreported|unreviewed|stalled|stopped`, its steps, tokens, cost, and report
path; `unreported` means the agent's last answer was not the report (implement) or the document (research) its mode
asks for. Its event journal (`.vise/sessions/<zone>/<stamp>.jsonl`) and full conversation transcript
(`<stamp>.transcript.jsonl`) stay next to it.

## How it works

- **Structured tools, no shell** — built-in declarative code index (definitions, outlines, symbol cards, references, writes),
  targeted file, diff, and VCS-history tools, and configurable project tools. Languages are defined in YAML; no LSP or ctags needed.
- **Isolated overlay & snapshots** — edits live in a per-session overlay over your workspace. Snapshots, diffs, restores,
  and continuations stay in Vise's store without polluting repository branches or touching your working tree.
- **Done gates** — work is accepted only after tests pass (local folder, SSH host, or custom script environment), test
  modifications pass safety checks, do-not-touch constraints hold, and a blind reviewer (seeing no brief or author report) approves.
- **Cost & cache control** — brief preloading with a symbol map, window-aware history trimming and compaction, and
  multi-provider pooling with concurrency seats, rate limits, sticky upstreams and automatic failover.

## Commands

| Command | Purpose |
|---|---|
| `vise init` | Prepare `.vise/`, inspect readiness (`--json`), print schemas (`--schema`), configure project/providers, and verify (`--check`, `--check-tests`). |
| `vise run` | Run an implementation task from a brief in a named `--zone`. |
| `vise continue` | Resume an interrupted session or continue it with follow-up instructions. |
| `vise review` | Run an independent blind review on a zone's changes or a branch. |
| `vise publish` | Publish a zone's work to a branch without touching the working tree. |
| `vise research` | Answer a question by reading the workspace without making edits. |
| `vise watch` | Watch active runs on this machine. |
| `vise stop` | Stop a running zone cleanly. |

Run `vise <command> --help` for full options.

## Configuration

- `.vise/vise.json` — project configuration, tracked in version control.
- `.vise/local.json` — machine-local overrides (untracked); objects merge key by key, other values replace.
- `~/.vise/providers.json` — models, routing, rate limits, and pool settings (`VISE_HOME` overrides `~/.vise`).

All files accept JSON with comments and trailing commas. Every setting is documented in [docs/configuration.md](docs/configuration.md). Worked examples, each with the measurement behind it, are in [examples/](examples/README.md).

## Web panel

`vise-dashboard` (`dashboard/`) is a read-only local web UI showing live runs, history, token/cost charts, provider limits,
diffs, and full transcripts across all `vise` processes on the machine. `vise` itself opens no ports. See
[dashboard/README.md](dashboard/README.md).

## Building from source

See [docs/building.md](docs/building.md).

## License

MIT; see [LICENSE](LICENSE).
