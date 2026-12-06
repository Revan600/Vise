# vise-dashboard

A local web panel for the runs of every `vise` process on this machine: what runs now, what ran in the last days,
what it cost, which provider seats are taken and which providers cool down.

It only reads files. It never writes into `.vise` or the Vise home, and it never starts `vise`.

## Use

```
npx vise-dashboard [--port 8787] [--home <dir>] [--days 2]
```

- `--port` - the port on `127.0.0.1` (default `8787`). The server listens on the loopback address only.
- `--home` - the Vise home (default: `VISE_HOME`, else `~/.vise`).
- `--days` - how many days of runs to show (default `2`).

Open `http://127.0.0.1:8787/`. The page polls `/api/state` every 2 seconds; a click on a run opens its card (events,
warnings, gate results, provider switches, the final report).

Requires Node.js 20 or newer; no runtime dependencies.

## What it reads

Every file it reads carries a format version; a version it does not know is shown as "unsupported format", never
guessed.

- In the Vise home, as described by [`src/Vise.Contracts/Host/HostFiles.cs`](../src/Vise.Contracts/Host/HostFiles.cs):
  `projects.json` (the projects Vise ran in), `runs/*.run` (live runs and their journals), `seats/*.holder` (taken
  provider seats) and `health.bin` (providers cooling down).
- In each known project, the event journals under `.vise/sessions/<zone>/<yyyyMMdd-HHmmss>.jsonl` and the reviewers'
  under `.vise/sessions/<zone>/review/round-<n>/`, as described by
  [`src/Vise.Contracts/Events/RunEvent.cs`](../src/Vise.Contracts/Events/RunEvent.cs), and the final report
  `<stamp>.md` next to a journal.

Journals are read incrementally: each poll reads only the bytes appended since the last one.

A run is **running** while a live run file lists its journal and its process is alive, **ended** when its last event
is `runner_end` (with that status), and **silent** otherwise: it stopped writing without an end.

`/api/run` reads only journals below the `.vise/sessions` of a project listed in `projects.json`.

## Develop

```
npm install
npm run build
npm test
```

## License

MIT
