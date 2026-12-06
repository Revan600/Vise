# vise-dashboard

A local web panel for the runs of every `vise` process on this machine: what runs now, what ran in the last days,
what it cost, how providers are used against their limits, and how the reviewer bench and A/B runs scored.

It only reads files. It never writes into a project or the Vise home, never starts or stops `vise`, and opens no
port other than its own on the loopback address. To stop a run, its card shows the `vise stop <zone>` line to copy.

## Use

```
npx vise-dashboard [--port 8787] [--home <dir>] [--days 2]
```

- `--port` - the port on `127.0.0.1` (default `8787`).
- `--home` - the Vise home (default: `VISE_HOME`, else `~/.vise`).
- `--days` - the window the page opens with (default `2`); the page offers 1, 2, 7 and 14 days.

Open `http://127.0.0.1:8787/`. Sections:

- **Runs** - live runs: zone and project, a sparkline of prompt tokens by step with marks at context trims and
  provider switches, provider (upstream, seat n of m), cost and steps, what the run does now, how long it has been
  silent; a seat wait is tagged; reviewers under their run.
- **History** - every run of the window, filtered by status and provider, sortable.
- **Providers** - seats taken of the limit, last-minute requests and input tokens against `rpm` and `tpm`, today's
  requests against `rpd`, cooling with its reason, and runs, steps, cost and cache hit over the window.
- **Bench** - review labels (reviewed, no review, must-finds found, clean work flagged, other findings, cost), an entry
  by label matrix, and per-arm numbers of A/B labels.
- **Projects** - runs, outcomes, cost and the last run of each known project.

A click on a run opens its card: provider path, key events, gates, review rounds, the work's diff, the final report,
cost by step and the tool calls with their inputs.

The page polls `/api/state` every 2 seconds and asks `/api/providers`, `/api/bench` and `/api/run` only for the open
section or card. Requires Node.js 20 or newer; no runtime dependencies.

## What it reads

Every file it reads carries a format version; a version it does not know is shown as "unsupported format", never
guessed. A file a writer holds for a moment keeps its last value.

- In the Vise home, as described by [`src/Vise.Contracts/Host/HostFiles.cs`](../src/Vise.Contracts/Host/HostFiles.cs):
  `projects.json`, `runs/*.run`, `seats/*.holder`, `health.bin` and `rate/<provider>.bin`; from `providers.json` only
  each provider's `name`, `maxConcurrent`, `rpm`, `tpm`, `rpd`, `enabled` and `reviewOnly` (keys are never read out).
- In each known project: the event journals under `.vise/sessions/<zone>/` (reviewers' under `review/round-<n>/`), as
  described by [`src/Vise.Contracts/Events/RunEvent.cs`](../src/Vise.Contracts/Events/RunEvent.cs); the final report
  `<stamp>.md` next to a journal; the session's `changes.diff`; the bench's `.vise/bench/entries.json` and its run
  folders under `.vise/cache/bench/`, scored as `src/Vise.Bench/Review/ReviewScore.cs` and
  `src/Vise.Bench/Ab/AbReport.cs` score them.

Journals are read incrementally: each poll reads only the bytes appended since the last one, and the summaries of the
last 14 days stay in memory, so moving between windows does not read them again. Nothing is cached on disk.

A run is **running** while a live run file lists its journal and its process is alive, **ended** when its last event
is `runner_end` (with that status), and **silent** otherwise: it stopped writing without an end.

`/api/run` reads only journals below the `.vise/sessions` or `.vise/cache/bench` of a project listed in
`projects.json`, links resolved.

## Develop

```
npm install
npm run build
npm test
```

## License

MIT
