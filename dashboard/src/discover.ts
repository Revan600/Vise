import fs from 'node:fs';
import path from 'node:path';

// Journals live at <root>/.vise/sessions/<zone>/<yyyyMMdd-HHmmss>.jsonl, a reviewer's at
// <root>/.vise/sessions/<zone>/review/round-<n>/<stamp>.jsonl, and a `vise review` run's at
// <root>/.vise/sessions/<zone>/review/<stamp>.jsonl. Other .jsonl files there are not journals.
const STAMP = /^(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})\.jsonl$/;
const ROUND = /^round-(\d+)$/;

export interface JournalRef {
  path: string;
  /** Project root, or '' when the path is not under a project's sessions. */
  project: string;
  zone: string;
  /** Review round for a reviewer's journal, null for a run. */
  round: number | null;
  /** A `vise review` run of the zone (its own run, its reviewers under round-<n>). */
  reviewRun: boolean;
  /** The session folder: <root>/.vise/sessions/<zone>. */
  sessionDir: string;
  /** A run of the project's bench: its label and the clone it ran in (<label>/work/<entry>-<provider> or <label>/ab/<cell>). */
  bench: { label: string; name: string } | null;
  /** The stamp of the file name, local time. */
  stamp: string;
  started: Date;
}

export function sessionsDir(root: string): string {
  return path.join(root, '.vise', 'sessions');
}

/** Reads the place of a journal from its path; null when the name is not a journal stamp. */
export function journalRef(file: string): JournalRef | null {
  const full = path.resolve(file);
  const m = STAMP.exec(path.basename(full));
  if (!m) return null;
  const started = new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +m[6]);
  let dir = path.dirname(full);
  let round: number | null = null;
  let reviewRun = false;
  const r = ROUND.exec(path.basename(dir));
  if (r && path.basename(path.dirname(dir)) === 'review') {
    round = Number(r[1]);
    dir = path.dirname(path.dirname(dir));
  } else if (path.basename(dir) === 'review') {
    reviewRun = true;
    dir = path.dirname(dir);
  }
  const sessions = path.dirname(dir);
  const vise = path.dirname(sessions);
  const workspace =
    path.basename(sessions) === 'sessions' && path.basename(vise) === '.vise' ? path.dirname(vise) : '';
  // A bench's clone lives in its project's cache: its runs are that project's.
  const project = ownerOf(workspace);
  const b = BENCH.exec(workspace + path.sep);
  return {
    path: full,
    project,
    zone: path.basename(dir),
    round,
    reviewRun,
    sessionDir: dir,
    bench: b ? { label: b[1], name: b[2] } : null,
    stamp: path.basename(full, '.jsonl'),
    started,
  };
}

function names(dir: string): fs.Dirent[] {
  try {
    return fs.readdirSync(dir, { withFileTypes: true });
  } catch {
    return [];
  }
}

function journalsIn(dir: string, since: Date, out: JournalRef[]): void {
  for (const d of names(dir)) {
    if (!d.isFile() || !STAMP.test(d.name)) continue;
    const ref = journalRef(path.join(dir, d.name));
    if (ref && ref.started >= since) out.push(ref);
  }
}

const CACHE = /[\\/]\.vise[\\/]cache[\\/]/;
const BENCH = /[\\/]\.vise[\\/]cache[\\/]bench[\\/]([^\\/]+)[\\/](?:work|ab)[\\/]([^\\/]+)[\\/]$/;

/** The project whose cache holds a workspace (a bench's clone), or the workspace itself. */
export function ownerOf(workspace: string): string {
  const m = CACHE.exec(workspace);
  return m ? workspace.slice(0, m.index) : workspace;
}

/** Projects as listed, without workspaces inside another project's cache (an older Vise listed bench clones). */
export function ownRoots(roots: string[]): string[] {
  return roots.filter((r) => !CACHE.test(r + '/'));
}

function sessionJournals(root: string, since: Date, out: JournalRef[]): void {
  const sessions = sessionsDir(root);
  for (const zone of names(sessions)) {
    if (!zone.isDirectory()) continue;
    const zoneDir = path.join(sessions, zone.name);
    journalsIn(zoneDir, since, out);
    const review = path.join(zoneDir, 'review');
    journalsIn(review, since, out);
    for (const round of names(review)) {
      if (round.isDirectory() && ROUND.test(round.name)) journalsIn(path.join(review, round.name), since, out);
    }
  }
}

/**
 * The journals of a project started at or after `since`, its bench's clones included (<label>/work/<clone> and
 * <label>/ab/<clone> under .vise/cache/bench). Only directory listings; no journal is opened.
 */
export function discover(root: string, since: Date): JournalRef[] {
  const out: JournalRef[] = [];
  sessionJournals(root, since, out);
  const bench = benchDirs(root).runs;
  for (const label of names(bench)) {
    if (!label.isDirectory()) continue;
    for (const kind of ['work', 'ab']) {
      const dir = path.join(bench, label.name, kind);
      for (const clone of names(dir)) {
        if (clone.isDirectory()) sessionJournals(path.join(dir, clone.name), since, out);
      }
    }
  }
  return out;
}

/** The bench of a project: entries and run folders. */
export function benchDirs(root: string): { entries: string; runs: string } {
  return { entries: path.join(root, '.vise', 'bench', 'entries.json'), runs: path.join(root, '.vise', 'cache', 'bench') };
}

/** The latest stamped journal of a session folder, as the bench picks it; null when there is none. */
export function latestJournal(sessionDir: string): string | null {
  let best: string | null = null;
  for (const d of names(sessionDir)) {
    if (d.isFile() && STAMP.test(d.name) && (best === null || d.name > best)) best = d.name;
  }
  return best === null ? null : path.join(sessionDir, best);
}

export function listDirs(dir: string): string[] {
  return names(dir)
    .filter((d) => d.isDirectory())
    .map((d) => d.name)
    .sort();
}

/** The final report next to a journal, written when the run ended. */
export function reportPath(journal: string): string {
  return journal.replace(/\.jsonl$/, '.md');
}
