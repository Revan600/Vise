# Vise

A harness for coding agents that work through tools, not a shell. A model gets a brief, reads and edits the project
through Vise's tools in a private layer over the working tree, and is done only when the project's gates say so: its
tests, the existing tests it changed, what the brief said not to touch, and a blind review by another model. The work
is then published as a branch; the working tree and the index are never touched.

One self-contained binary (Native AOT); the only thing it needs from the machine is the version control (git).

## Build

```
dotnet build Vise.slnx -c Release
dotnet test --solution Vise.slnx -c Release
dotnet publish src/Vise.Cli -c Release -r <rid> -o artifacts/vise   # win-x64, linux-x64, osx-arm64, ...
```

The SDK version is pinned in `global.json`. Tests that run commands need `python3` or `python` on `PATH`.

## Quick start

```
cd my-project
vise init                                  # .vise/ with its .gitignore
# describe the project's tests in .vise/vise.json, the providers in ~/.vise/providers.json (see below)
vise run --zone fix-total --brief brief.md --provider my-model
vise review --zone fix-total --provider reviewer-model   # again after a rework, or on its own
vise publish --zone fix-total --branch fix-total
```

Other commands: `research` answers a question by reading the workspace, `continue` goes on with a session,
`watch` shows the runs of the machine, `stop` stops them. `vise <command> --help` lists the options.

A run prints `VISE STATUS: ok|blocked|fail|unreviewed`, its steps, tokens and cost, and the path of its report. Its
journal (`.vise/sessions/<zone>/<stamp>.jsonl`) and transcript (`<stamp>.transcript.jsonl`) stay next to it.

## Configuration

- `.vise/vise.json` - the project's configuration, under version control.
- `.vise/local.json` - this machine's settings over it, kept out of version control: an object goes into the same
  object of `vise.json` key by key, anything else replaces it.
- `~/.vise/providers.json` - the models (the Vise home is `VISE_HOME` when set). Keys come from the provider's
  environment variable, its key file, or `~/.vise/keys/<name>`.

Both files take comments and trailing commas. Every key is described in [docs/configuration.md](docs/configuration.md).

## The panel

`dashboard/` is a read-only web panel for the runs of every `vise` process on the machine: see
[dashboard/README.md](dashboard/README.md).

## License

MIT; see [LICENSE](LICENSE).
