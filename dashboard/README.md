# vise-dashboard

A local web panel for the runs of every `vise` process on this machine: what runs now, what ran in the last days,
what it cost, and how providers are used against their limits.

It only reads files. It never writes into a project or the Vise home, never starts or stops `vise`, and opens no
port other than its own on the loopback address.

## Use

```
npx vise-dashboard start [--port 8787] [--home <dir>] [--days 2] [--foreground] [--json]
npx vise-dashboard status [--home <dir>] [--json]
npx vise-dashboard stop [--home <dir>] [--json]
npx vise-dashboard restart [--port 8787] [--home <dir>] [--days 2] [--json]
```

`npx vise-dashboard` with no subcommand runs `start` and detaches into the background (its state file and log live in
the OS temp directory, never in a project or the Vise home). Pass `--foreground` to keep it attached to the terminal.

- `--port` - the port on `127.0.0.1` (default `8787`).
- `--home` - the Vise home (default: `VISE_HOME`, else `~/.vise`).
- `--days` - the window the page opens with (default `2`); the page offers 1, 2, 7 and 14 days.
- `--foreground` - stay attached to the current terminal instead of daemonizing.
- `--json` - machine-readable status output.

Open `http://127.0.0.1:8787/`. Sections:

- **Runs** - master-detail split view with live runs pinned at top, recent runs below, instant search (`/`), status and
  provider filters, nested review rounds, and keyboard navigation (`j` / `k`). Selecting a run opens its inspector with
  tabs for **Overview** (interactive context & cost chart, review rounds, compactions, warnings, final report),
  **Transcript** (filterable, searchable conversation with live follow and collapsible tool calls/results), **Diff**
  (file-indexed unified diff viewer), and **Timeline & Gates**.
- **Providers** - capacity gauges for seats, `rpm`, `tpm`, and `rpd`, cooling alerts, and window usage.
- **Projects** - pass-rate summary, spend, and one-click drill-down into a project's runs.

The page polls `/api/state` every 2 seconds and asks `/api/providers` and `/api/run` only for the active view or when a
selected run's events advance. Built as a single-file SPA with zero runtime dependencies; requires Node.js 20 or newer.

## What it reads

Every file it reads carries a format version; a version it does not know is shown as "unsupported format", never
guessed. A file a writer holds for a moment keeps its last value.

- In the Vise home, as described by [`src/Vise.Contracts/Host/HostFiles.cs`](../src/Vise.Contracts/Host/HostFiles.cs):
  `projects.json`, `runs/*.run`, `seats/*.holder`, `health.bin` and `rate/<provider>.bin`; from `providers.json` only
  each provider's `name`, `maxConcurrent`, `rpm`, `tpm`, `rpd`, `enabled` and `reviewOnly` (keys are never read out).
- In each known project: the event journals under `.vise/sessions/<zone>/` (reviewers' under `review/round-<n>/`), as
  described by [`src/Vise.Contracts/Events/RunEvent.cs`](../src/Vise.Contracts/Events/RunEvent.cs), and those of its
  reviews of pushed branches under `.vise/cache/reviews/<zone>/.vise/sessions/`; next to a journal the final report
  `<stamp>.md` and the transcript `<stamp>.transcript.jsonl`; the session's `changes.diff`
  ([`src/Vise.Contracts/Host/HostFiles.cs`](../src/Vise.Contracts/Host/HostFiles.cs), `SessionFiles`).

Journals are read incrementally: each poll reads only the bytes appended since the last one, and the summaries of the
last 14 days stay in memory, so moving between windows does not read them again. Nothing is cached on disk. The
projects are searched for journals again only when `projects.json` or the run files change: Vise lists each journal a
run opens in the run's file and deletes the file when the run ends. A journal that ended and that no live run lists has
no writer left and is not looked at again.

A run is **running** while a live run file lists its journal and its process is alive, **ended** when its last event
is `runner_end` (with that status), and **silent** otherwise: it stopped writing without an end.

`/api/run` reads only journals below the `.vise/sessions` or `.vise/cache/reviews` of a project listed in
`projects.json`, links resolved.

## Develop

```
npm install
npm run build
npm test
```

## License

MIT
