import fs from 'node:fs';
import type { RunFile } from './contract.js';
import { type JournalRef, discover, journalRef, reportPath } from './discover.js';
import { HomeReader } from './home.js';
import { type JournalSummary, type Tokens, JournalTracker, doing } from './journal.js';
import { errorCode, pathKey } from './paths.js';

export type RunStatus = 'running' | 'ended' | 'silent' | 'unsupported';

export interface RunRow {
  journal: string;
  project: string;
  zone: string;
  round: number | null;
  /** The run's journal for a reviewer's row. */
  parent: string | null;
  start: string;
  mode: string | null;
  provider: string | null;
  model: string | null;
  servedBy: string | null;
  steps: number;
  costUsd: number;
  tokens: Tokens;
  status: RunStatus;
  /** runner_end status of an ended run. */
  endStatus: string | null;
  endedAt: string | null;
  doing: string | null;
  lastEventAt: string | null;
  silentMs: number | null;
  wallMs: number | null;
  pid: number | null;
  runId: string | null;
  warnings: number;
  switches: number;
  hasReport: boolean;
  unsupported: string | null;
}

export interface State {
  generatedAt: string;
  home: string;
  days: number;
  projects: string[];
  problems: string[];
  kpis: { running: number; endedTodayOk: number; endedTodayNotOk: number; costToday: number; costWindow: number };
  runs: RunRow[];
  costByProvider: { provider: string; costUsd: number; steps: number }[];
  seats: { provider: string; seat: number | null; pid: number | null; since: string | null; run: string | null; unsupported: string | null }[];
  cooling: { provider: string; until: string; reason: string }[];
  liveRuns: { id: string | null; pid: number | null; alive: boolean; zone: string | null; started: string | null; unsupported: string | null }[];
}

export interface StateOptions {
  home: string;
  days: number;
  now?: () => Date;
  isAlive?: (pid: number) => boolean;
}

export function processAlive(pid: number): boolean {
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    // EPERM: it exists, it is someone else's.
    return errorCode(e) === 'EPERM';
  }
}

function sameLocalDay(a: Date, b: Date): boolean {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
}

interface LiveEntry {
  run: RunFile;
  alive: boolean;
}

/** Builds the dashboard state from the Vise home and the journals of its projects. */
export class StateBuilder {
  readonly homeReader: HomeReader;
  readonly tracker = new JournalTracker();
  private readonly now: () => Date;
  private readonly isAlive: (pid: number) => boolean;

  constructor(private readonly options: StateOptions) {
    this.homeReader = new HomeReader(options.home);
    this.now = options.now ?? (() => new Date());
    this.isAlive = options.isAlive ?? processAlive;
  }

  /** The known project roots; journals may be read only below their sessions. */
  projectRoots(): string[] {
    return this.homeReader.read().projects?.value ?? [];
  }

  build(): State {
    const now = this.now();
    const snap = this.homeReader.read();
    const problems: string[] = [];
    if (snap.projects?.unsupported) problems.push(`projects.json: unsupported format (${snap.projects.unsupported})`);
    if (snap.health?.unsupported) problems.push(`health.bin: unsupported format (${snap.health.unsupported})`);
    const roots = snap.projects?.value ?? [];

    const live = new Map<string, LiveEntry>();
    const liveRuns: State['liveRuns'] = [];
    for (const item of snap.runs) {
      if (!item.value) {
        liveRuns.push({ id: null, pid: null, alive: false, zone: null, started: null, unsupported: item.unsupported ?? null });
        continue;
      }
      const run = item.value;
      const alive = this.isAlive(run.pid);
      liveRuns.push({ id: run.id, pid: run.pid, alive, zone: run.zone, started: run.started, unsupported: null });
      for (const j of run.journals) live.set(pathKey(j), { run, alive });
    }

    const since = new Date(now.getTime() - this.options.days * 86_400_000);
    const refs = new Map<string, JournalRef>();
    for (const root of roots) {
      for (const ref of discover(root, since)) refs.set(pathKey(ref.path), ref);
    }
    for (const [key, entry] of live) {
      if (!entry.alive || refs.has(key)) continue;
      const file = entry.run.journals.find((j) => pathKey(j) === key)!;
      const ref = journalRef(file);
      if (ref) refs.set(key, ref);
    }

    const rows: RunRow[] = [];
    const summaries: JournalSummary[] = [];
    for (const [key, ref] of refs) {
      const s = this.tracker.read(ref.path);
      if (s && !s.unsupported) summaries.push(s);
      rows.push(this.row(ref, s, live.get(key), now));
    }
    this.tracker.keepOnly(new Set([...refs.values()].map((r) => r.path)));
    linkReviewers(rows, live);
    rows.sort((a, b) => (a.start < b.start ? 1 : a.start > b.start ? -1 : 0));

    const kpis = { running: 0, endedTodayOk: 0, endedTodayNotOk: 0, costToday: 0, costWindow: 0 };
    const byProvider = new Map<string, { costUsd: number; steps: number }>();
    for (const r of rows) {
      kpis.costWindow += r.costUsd;
      if (sameLocalDay(new Date(r.start), now)) kpis.costToday += r.costUsd;
      if (r.round !== null) continue;
      if (r.status === 'running') kpis.running++;
      if (r.status === 'ended' && r.endedAt && sameLocalDay(new Date(r.endedAt), now)) {
        if (r.endStatus === 'ok') kpis.endedTodayOk++;
        else kpis.endedTodayNotOk++;
      }
    }
    for (const s of summaries) {
      for (const [p, v] of Object.entries(s.byProvider)) {
        const acc = byProvider.get(p) ?? { costUsd: 0, steps: 0 };
        acc.costUsd += v.costUsd;
        acc.steps += v.steps;
        byProvider.set(p, acc);
      }
    }

    const nowSec = now.getTime() / 1000;
    return {
      generatedAt: now.toISOString(),
      home: snap.home,
      days: this.options.days,
      projects: roots,
      problems,
      kpis,
      runs: rows,
      costByProvider: [...byProvider]
        .map(([provider, v]) => ({ provider, ...v }))
        .sort((a, b) => b.costUsd - a.costUsd),
      seats: snap.seats
        .filter((s) => s.unsupported || (s.value && this.isAlive(s.value.pid)))
        .map((s) => ({
          provider: s.value?.provider ?? fileName(s.file),
          seat: s.seat,
          pid: s.value?.pid ?? null,
          since: s.value?.since ?? null,
          run: s.value?.run ?? null,
          unsupported: s.unsupported ?? null,
        })),
      cooling: (snap.health?.value ?? [])
        .filter((c) => c.until > nowSec)
        .sort((a, b) => a.until - b.until)
        .map((c) => ({ provider: c.provider, until: new Date(c.until * 1000).toISOString(), reason: c.reason })),
      liveRuns,
    };
  }

  private row(ref: JournalRef, s: JournalSummary | null, live: LiveEntry | undefined, now: Date): RunRow {
    const start = s?.firstTs ?? ref.started.toISOString();
    const startMs = Date.parse(start);
    const lastMs = s?.lastTs ? Date.parse(s.lastTs) : null;
    let status: RunStatus;
    if (s?.unsupported) status = 'unsupported';
    else if (s?.end) status = 'ended';
    else if (live?.alive) status = 'running';
    else status = 'silent';

    let wallMs: number | null = null;
    if (status === 'ended' && s?.end) wallMs = s.end.wallMs > 0 ? s.end.wallMs : Date.parse(s.end.ts) - startMs;
    else if (status === 'running') wallMs = now.getTime() - startMs;
    else if (status === 'silent' && lastMs !== null) wallMs = lastMs - startMs;

    return {
      journal: ref.path,
      project: ref.project,
      zone: s?.zone ?? ref.zone,
      round: ref.round,
      parent: null,
      start,
      mode: s?.mode ?? null,
      provider: s?.provider ?? null,
      model: s?.model ?? null,
      servedBy: s?.servedBy ?? null,
      steps: s?.steps ?? 0,
      costUsd: s?.costUsd ?? 0,
      tokens: s ? { ...s.tokens } : { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 },
      status,
      endStatus: status === 'ended' ? s!.end!.status : null,
      endedAt: status === 'ended' ? s!.end!.ts : null,
      doing: status === 'running' && s ? doing(s) : null,
      lastEventAt: s?.lastTs ?? null,
      silentMs: status === 'running' || status === 'silent' ? now.getTime() - (lastMs ?? startMs) : null,
      wallMs,
      pid: live?.run.pid ?? null,
      runId: live?.run.id ?? null,
      warnings: s?.warnings ?? 0,
      switches: s?.switches ?? 0,
      hasReport: status === 'ended' && fs.existsSync(reportPath(ref.path)),
      unsupported: s?.unsupported ?? null,
    };
  }
}

// A reviewer belongs to the run whose registry entry lists both journals, else to the latest run of its zone
// that started before it.
function linkReviewers(rows: RunRow[], live: Map<string, LiveEntry>): void {
  const runs = rows.filter((r) => r.round === null);
  for (const r of rows) {
    if (r.round === null) continue;
    const entry = live.get(pathKey(r.journal));
    const listed = entry?.run.journals.find((j) => pathKey(j) !== pathKey(r.journal) && journalRef(j)?.round === null);
    if (listed) {
      r.parent = runs.find((x) => pathKey(x.journal) === pathKey(listed))?.journal ?? listed;
      continue;
    }
    const own = journalRef(r.journal);
    let best: JournalRef | null = null;
    for (const x of runs) {
      const ref = journalRef(x.journal);
      if (!own || !ref || ref.zone !== own.zone || pathKey(ref.project) !== pathKey(own.project)) continue;
      if (ref.stamp > own.stamp) continue;
      if (!best || ref.stamp > best.stamp) best = ref;
    }
    r.parent = best?.path ?? null;
  }
}

function fileName(file: string): string {
  return file.replace(/^.*[\\/]/, '');
}
