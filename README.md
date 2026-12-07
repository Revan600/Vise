# Vise

A harness for coding agents that work through tools, not a shell. A model gets a brief, reads and edits the project
through Vise's tools in a private overlay over the working tree, and finishes only when the project's gates pass:
build and tests, checks on changed tests, do-not-touch rules, and an independent blind review by another model. Finished
work is published cleanly as a git branch; your working tree and index are never touched.

One self-contained Native AOT binary (`git` is the only system requirement — no .NET runtime, Python, LSP or ctags).

## Install

```bash
npm install -g vise-cli
```

Or run without installing globally:

```bash
npx vise-cli --help
```

The optional local monitoring panel is a separate package:

```bash
npx vise-dashboard
```

To build from source instead, see [docs/building.md](docs/building.md).

## Quick start

1. Initialize Vise in your repository (creates `.vise/` and ignores local state in git):

```bash
cd my-project
vise init
```

2. Add a model provider in `~/.vise/providers.json` (keys are read from `keyEnv`, `keyFile`, or `~/.vise/keys/<name>`):

```jsonc
{
  "providers": [
    {
      "name": "my-model",
      "api": "openAi",
      "url": "https://openrouter.ai/api/v1/chat/completions",
      "model": "deepseek/deepseek-chat",
      "thinking": "openRouter",
      "keyEnv": "OPENROUTER_API_KEY"
    }
  ]
}
```

3. Configure your project's build and test commands in `.vise/vise.json` (see [docs/configuration.md](docs/configuration.md) for all options):

```jsonc
{
  "build": { "command": "dotnet build -c Release" },
  "tests": {
    "command": "dotnet test {selection}",
    "selection": { "format": "--filter \"{items}\"", "item": "FullyQualifiedName~{name}", "separator": "|" },
    "results": { "format": "trx", "files": "**/*.trx" },
    "files": ["tests/**"]
  }
}
```

4. Run a task, review the result, and publish it to a branch:

```bash
vise run --zone fix-total --brief brief.md --provider my-model
vise review --zone fix-total --provider reviewer-model   # optional standalone or re-review
vise publish --zone fix-total --branch fix-total
```

A run prints `VISE STATUS: ok|blocked|fail|unreviewed`, its steps, tokens, cost, and report path. Its event journal
(`.vise/sessions/<zone>/<stamp>.jsonl`) and full conversation transcript (`<stamp>.transcript.jsonl`) stay next to it.

## How it works

- **Structured tools, no shell** — built-in declarative code index (definitions, outlines, symbol cards, references, writes),
  targeted file/diff/git-history tools, and configurable project tools. Languages are defined in YAML; no LSP or ctags needed.
- **Isolated overlay & snapshots** — edits live in a per-session overlay over your workspace. Snapshots, diffs, restores,
  and continuations stay in Vise's store without polluting git branches or touching your working tree.
- **Done gates** — work is accepted only after tests pass (local folder, SSH host, or custom script environment), test
  modifications pass safety checks, do-not-touch constraints hold, and a blind reviewer (seeing no brief or author report) approves.
- **Cost & cache control** — brief preloading with a symbol map, cache-price-aware history trimming, and multi-provider
  pooling with concurrency seats, rate limits, sticky upstreams and automatic failover.

## Commands

| Command | Purpose |
|---|---|
| `vise init` | Create `.vise/` and add local/session paths to `.gitignore`. |
| `vise run` | Run an implementation task from a brief in a named `--zone`. |
| `vise continue` | Continue an existing session with follow-up instructions. |
| `vise review` | Run an independent blind review on a zone's changes or a branch. |
| `vise publish` | Publish a zone's work as a git branch without touching the working tree. |
| `vise research` | Answer a question by reading the workspace without making edits. |
| `vise watch` | Watch active runs on this machine. |
| `vise stop` | Stop a running zone cleanly. |

Run `vise <command> --help` for full options.

## Configuration

- `.vise/vise.json` — project configuration, tracked in version control.
- `.vise/local.json` — machine-local overrides (untracked); objects merge key by key, other values replace.
- `~/.vise/providers.json` — models, routing, rate limits, and pool settings (`VISE_HOME` overrides `~/.vise`).

All files accept JSON with comments and trailing commas. Every setting is documented in [docs/configuration.md](docs/configuration.md).

## Web panel

`vise-dashboard` (`dashboard/`) is a read-only local web UI showing live runs, history, token/cost charts, provider limits,
diffs, and full transcripts across all `vise` processes on the machine. `vise` itself opens no ports. See
[dashboard/README.md](dashboard/README.md).

## Building from source

See [docs/building.md](docs/building.md).

## License

MIT; see [LICENSE](LICENSE).
