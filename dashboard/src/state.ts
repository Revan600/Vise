import fs from 'node:fs';
import type { RunFile } from './contract.js';
import { type JournalRef, discover, journalRef, reportPath, ownRoots } from './discover.js';
import { type HomeSnapshot, HomeReader } from './home.js';
import { type JournalSummary, type Tokens, JournalTracker, doing } from './journal.js';
import { errorCode, pathKey } from './paths.js';

export type RunStatus = 'running' | 'ended' | 'silent' | 'unsupported';

export interface RunRow {
  journal: string;
  project: string;
  zone: string;
  /** The zone's folder name: what `vise stop` takes. */
  sessionZone: string;
  round: number | null;
  reviewRun: boolean;
  /** The run's journal for a reviewer's row. */
  parent: string | null;
  start: string;
  mode: string | null;
  provider: string | null;
  model: string | null;
  servedBy: string | null;
  /** Seat number (from 1) and the provider's seats, while the run holds one. */
  seat: { n: number; of: number } | null;
  waitingSeat: boolean;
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
  trims: number;
  compactions: number;
  hasReport: boolean;
  unsupported: string | null;
  /** Prompt tokens of the last step and the largest of the run; null before the first reply. */
  context: { now: number; peak: number } | null;
}

export interface Kpis {
  running: number;
  waitingSeat: number;
  endedTodayOk: number;
  endedTodayNotOk: number;
  costToday: number;
  costWindow: number;
  /** Cache-read tokens over all input tokens in the window; null without input. */
  cacheHit: number | null;
}

export interface ProjectRow {
  root: string;
  runs: number;
  ok: number;
  notOk: number;
  running: number;
  costUsd: number;
  lastRun: string | null;
}

export interface State {
  generatedAt: string;
  home: string;
  days: number;
  project: string | null;
  projects: string[];
  problems: string[];
  kpis: Kpis;
  runs: RunRow[];
  projectRows: ProjectRow[];
  seats: { provider: string; seat: number | null; pid: number | null; since: string | null; run: string | null; unsupported: string | null }[];
  cooling: { provider: string; until: string; reason: string }[];
}

export interface StateOptions {
  home: string;
  days: number;
  now?: () => Date;
  isAlive?: (pid: number) => boolean;
}

/** What a view asks for: the window in days and, optionally, one project. */
export interface View {
  days?: number;
  project?: string | null;
}

/** The runs of a view with what the other builders need. */
export interface Collected {
  now: Date;
  days: number;
  project: string | null;
  snap: HomeSnapshot;
  rows: RunRow[];
  summaries: Map<string, JournalSummary>;
  roots: string[];
  problems: string[];
}

// Journals of the longest window stay in memory, so moving between windows does not read them again.
const KEEP_DAYS = 14;

/**
 * A run lives while its process holds its lock file, which Vise deletes when it lets go: without the lock the run is
 * over even when another process got its id since. A run killed on Linux or macOS leaves its lock behind; there a
 * process that started after the run did is another one with the same id (Linux tells the start; elsewhere the id
 * alone answers).
 */
export function runAlive(runFile: string, pid: number, started: string, isAlive: (pid: number) => boolean): boolean {
  return fs.existsSync(runFile.replace(/\.run$/, '.lock')) && isAlive(pid) && !startedAfter(pid, started);
}

// Linux: /proc/<pid>/stat gives the start in clock ticks (100 a second) after boot, /proc/stat the boot time. A few
// seconds of slack: the run writes its start a moment after its process began.
export function startedAfter(
  pid: number, started: string, read: (file: string) => string = (f) => fs.readFileSync(f, 'utf8'), platform: string = process.platform,
): boolean {
  if (platform !== 'linux') return false;
  try {
    const stat = read(`/proc/${pid}/stat`);
    // The name in parentheses may hold spaces: the fields count from after its closing one (field 3 on).
    const ticks = Number(stat.slice(stat.lastIndexOf(')') + 2).split(' ')[19]);
    const boot = Number(/^btime (\d+)$/m.exec(read('/proc/stat'))?.[1]);
    const runStart = Date.parse(started) / 1000;
    if (!Number.isFinite(ticks) || !Number.isFinite(boot) || !Number.isFinite(runStart)) return false;
    return boot + ticks / 100 > runStart + 5;
  } catch {
    return false;
  }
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

export function sameLocalDay(a: Date, b: Date): boolean {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
}

export function cacheHit(t: Tokens): number | null {
  const all = t.input + t.cacheRead + t.cacheWrite;
  return all > 0 ? t.cacheRead / all : null;
}

interface LiveEntry {
  run: RunFile;
  alive: boolean;
}

/** Builds the dashboard state from the Vise home and the journals of its projects. */
export class StateBuilder {
  readonly homeReader: HomeReader;
  readonly tracker = new JournalTracker();
  readonly now: () => Date;
  readonly isAlive: (pid: number) => boolean;

  constructor(private readonly options: StateOptions) {
    this.homeReader = new HomeReader(options.home);
    this.now = options.now ?? (() => new Date());
    this.isAlive = options.isAlive ?? processAlive;
  }

  /**
   * The journals the last walk of the projects found, by the days it kept, with what it was made for: the projects and
   * the journals every run file lists. Vise lists each journal a run opens (its reviewers' too) in the run's file and
   * deletes the file when the run ends, so the walk is made again only when that list or the projects changed.
   */
  private readonly found = new Map<number, { key: string; refs: Promise<JournalRef[]> }>();

  // A walk under way is shared: views that ask while it runs wait for the same one.
  private discovered(roots: string[], snap: HomeSnapshot, keepDays: number, keepSince: Date): Promise<JournalRef[]> {
    const key = [...roots, ...snap.runs.flatMap((r) => [r.file, ...(r.value?.journals ?? [])])].join('\n');
    const last = this.found.get(keepDays);
    if (last && last.key === key) return last.refs;
    const refs = Promise.all(roots.map((root) => discover(root, keepSince))).then((found) => found.flat());
    this.found.set(keepDays, { key, refs });
    return refs;
  }

  /** Whether an ended run's report is there, once the answer cannot change. */
  private readonly reports = new Map<string, boolean>();

  // Vise writes the report right after runner_end: a missing one is final only while no live run writes the journal.
  private hasReport(journal: string, settled: boolean): boolean {
    const known = this.reports.get(journal);
    if (known !== undefined && (known || settled)) return known;
    const found = fs.existsSync(reportPath(journal));
    if (found || settled) this.reports.set(journal, found);
    return found;
  }

  /** The known project roots; files may be read only below their .vise. */
  projectRoots(): string[] {
    return ownRoots(this.homeReader.read().projects?.value ?? []);
  }

  async collect(view: View = {}): Promise<Collected> {
    const now = this.now();
    const days = view.days ?? this.options.days;
    const snap = this.homeReader.read();
    const problems: string[] = [];
    if (snap.projects?.unsupported) problems.push(`projects.json: unsupported format (${snap.projects.unsupported})`);
    if (snap.health?.unsupported) problems.push(`health.bin: unsupported format (${snap.health.unsupported})`);
    const roots = ownRoots(snap.projects?.value ?? []);
    const project = view.project ? (roots.find((r) => pathKey(r) === pathKey(view.project!)) ?? null) : null;
    const maxConcurrent = new Map((snap.providers?.value ?? []).map((p) => [p.name.toLowerCase(), p.maxConcurrent]));

    const live = new Map<string, LiveEntry>();
    for (const item of snap.runs) {
      if (!item.value) continue;
      const alive = runAlive(item.file, item.value.pid, item.value.started, this.isAlive);
      for (const j of item.value.journals) live.set(pathKey(j), { run: item.value, alive });
    }

    const keepDays = Math.max(days, KEEP_DAYS);
    const keepSince = new Date(now.getTime() - keepDays * 86_400_000);
    const since = new Date(now.getTime() - days * 86_400_000);
    const known = new Set<string>();
    const refs = new Map<string, JournalRef>();
    for (const ref of await this.discovered(roots, snap, keepDays, keepSince)) {
      if (ref.started < keepSince) continue;
      known.add(ref.path);
      if (ref.started >= since) refs.set(pathKey(ref.path), ref);
    }
    for (const [key, entry] of live) {
      if (!entry.alive || refs.has(key)) continue;
      const file = entry.run.journals.find((j) => pathKey(j) === key)!;
      const ref = journalRef(file);
      if (ref) {
        refs.set(key, ref);
        known.add(ref.path);
      }
    }
    this.tracker.keepOnly(known);

    const rows: RunRow[] = [];
    const summaries = new Map<string, JournalSummary>();
    for (const [key, ref] of refs) {
      const entry = live.get(key);
      // Only a live run writes its journals: one that ended and that no live run lists is not looked at again.
      const s = (entry?.alive ? null : this.tracker.ended(ref.path)) ?? this.tracker.read(ref.path);
      if (s) summaries.set(ref.path, s);
      const report = s?.end && !s.unsupported ? this.hasReport(ref.path, !entry?.alive) : false;
      rows.push(row(ref, s, entry, now, maxConcurrent, report));
    }
    for (const f of this.reports.keys()) {
      if (!known.has(f)) this.reports.delete(f);
    }
    linkReviewers(rows, live);
    rows.sort((a, b) => (a.start < b.start ? 1 : a.start > b.start ? -1 : 0));
    const shown = project ? rows.filter((r) => pathKey(r.project) === pathKey(project)) : rows;
    return { now, days, project, snap, rows: shown, summaries, roots, problems };
  }

  async build(view: View = {}): Promise<State> {
    return this.state(await this.collect(view));
  }

  /** The state of collected runs: what /api/state answers. */
  state(c: Collected): State {
    const { now, snap } = c;
    const kpis: Kpis = { running: 0, waitingSeat: 0, endedTodayOk: 0, endedTodayNotOk: 0, costToday: 0, costWindow: 0, cacheHit: null };
    const tokens: Tokens = { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 };
    for (const r of c.rows) {
      kpis.costWindow += r.costUsd;
      tokens.input += r.tokens.input;
      tokens.cacheRead += r.tokens.cacheRead;
      tokens.cacheWrite += r.tokens.cacheWrite;
      if (sameLocalDay(new Date(r.start), now)) kpis.costToday += r.costUsd;
      if (r.parent !== null) continue;
      if (r.status === 'running') {
        kpis.running++;
        if (r.waitingSeat) kpis.waitingSeat++;
      }
      if (r.status === 'ended' && r.endedAt && sameLocalDay(new Date(r.endedAt), now)) {
        if (r.endStatus === 'ok') kpis.endedTodayOk++;
        else kpis.endedTodayNotOk++;
      }
    }
    kpis.cacheHit = cacheHit(tokens);

    const nowSec = now.getTime() / 1000;
    return {
      generatedAt: now.toISOString(),
      home: snap.home,
      days: c.days,
      project: c.project,
      projects: c.roots,
      problems: c.problems,
      kpis,
      runs: c.rows,
      projectRows: projectRows(c.project ? [c.project] : c.roots, c.rows),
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
    };
  }

  /** Whether a live run file lists the journal and its process lives. */
  isLive(journal: string): boolean {
    for (const item of this.homeReader.read().runs) {
      if (item.value && item.value.journals.some((j) => pathKey(j) === pathKey(journal))) return runAlive(item.file, item.value.pid, item.value.started, this.isAlive);
    }
    return false;
  }
}

function row(
  ref: JournalRef, s: JournalSummary | null, live: LiveEntry | undefined, now: Date, maxConcurrent: Map<string, number>, report: boolean,
): RunRow {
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

  // Seat -1 is a provider without a limit of runs at once.
  const seat = s?.seat && s.seat.seat >= 0 ? { n: s.seat.seat + 1, of: maxConcurrent.get(s.seat.provider.toLowerCase()) ?? 0 } : null;
  const fallbackZone = ref.round !== null || ref.reviewRun ? `${ref.zone}/review` : ref.zone;
  return {
    journal: ref.path,
    project: ref.project,
    zone: s?.zone ?? fallbackZone,
    sessionZone: ref.zone,
    round: ref.round,
    reviewRun: ref.reviewRun,
    parent: null,
    start,
    mode: s?.mode ?? null,
    provider: s?.provider ?? null,
    model: s?.model ?? null,
    servedBy: s?.servedBy ?? null,
    seat: status === 'running' ? seat : null,
    waitingSeat: status === 'running' && s?.lastType === 'seat_wait',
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
    trims: s?.trims.length ?? 0,
    compactions: s?.compactions.length ?? 0,
    hasReport: status === 'ended' && report,
    unsupported: s?.unsupported ?? null,
    context: s && s.prompts.length ? { now: s.prompts[s.prompts.length - 1], peak: Math.max(...s.prompts) } : null,
  };
}

export function projectRows(roots: string[], rows: RunRow[]): ProjectRow[] {
  const out = new Map<string, ProjectRow>();
  for (const root of roots) out.set(pathKey(root), { root, runs: 0, ok: 0, notOk: 0, running: 0, costUsd: 0, lastRun: null });
  for (const r of rows) {
    const p = out.get(pathKey(r.project));
    if (!p) continue;
    p.costUsd += r.costUsd;
    // A reviewer of a run is part of that run; one standing alone (vise review) is a run of its own.
    if (r.parent !== null) continue;
    p.runs++;
    if (r.status === 'running') p.running++;
    else if (r.status === 'ended' && r.endStatus === 'ok') p.ok++;
    else p.notOk++;
    if (!p.lastRun || r.start > p.lastRun) p.lastRun = r.start;
  }
  return [...out.values()];
}

// A reviewer belongs to the run whose registry entry lists both journals, else to the latest run of its session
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
      if (!own || !ref || pathKey(ref.sessionDir) !== pathKey(own.sessionDir)) continue;
      if (ref.stamp > own.stamp) continue;
      if (!best || ref.stamp > best.stamp) best = ref;
    }
    r.parent = best?.path ?? null;
  }

  // A `vise review` run talks to no model itself: its reviewer is the run people look at, and stands in its place.
  for (const run of runs) {
    if (!run.reviewRun || run.steps > 0) continue;
    const children = rows.filter((x) => x.parent !== null && pathKey(x.parent) === pathKey(run.journal));
    if (children.length === 0) continue;
    for (const c of children) c.parent = null;
    rows.splice(rows.indexOf(run), 1);
  }
}

function fileName(file: string): string {
  return file.replace(/^.*[\\/]/, '');
}
