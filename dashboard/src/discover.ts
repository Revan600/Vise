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
  // A review's clone lives in its project's cache: its runs are that project's.
  const project = ownerOf(workspace);
  return {
    path: full,
    project,
    zone: path.basename(dir),
    round,
    reviewRun,
    sessionDir: dir,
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

// The walk for journals reads the disk without holding the event loop: a slow disk delays it, not the other requests.
async function listing(dir: string): Promise<fs.Dirent[]> {
  try {
    return await fs.promises.readdir(dir, { withFileTypes: true });
  } catch {
    return [];
  }
}

async function exists(p: string): Promise<boolean> {
  try {
    await fs.promises.access(p);
    return true;
  } catch {
    return false;
  }
}

async function journalsIn(dir: string, since: Date): Promise<JournalRef[]> {
  const out: JournalRef[] = [];
  for (const d of await listing(dir)) {
    if (!d.isFile() || !STAMP.test(d.name)) continue;
    const ref = journalRef(path.join(dir, d.name));
    if (ref && ref.started >= since) out.push(ref);
  }
  return out;
}

const CACHE = /[\\/]\.vise[\\/]cache[\\/]/;

/** The project whose cache holds a workspace (a review's clone), or the workspace itself. */
export function ownerOf(workspace: string): string {
  const m = CACHE.exec(workspace);
  return m ? workspace.slice(0, m.index) : workspace;
}

/** Projects as listed, without workspaces inside another project's cache (an older Vise listed such clones). */
export function ownRoots(roots: string[]): string[] {
  return roots.filter((r) => !CACHE.test(r + '/'));
}

async function zoneJournals(zoneDir: string, since: Date): Promise<JournalRef[]> {
  const review = path.join(zoneDir, 'review');
  const rounds = (await listing(review)).filter((d) => d.isDirectory() && ROUND.test(d.name));
  const found = await Promise.all([
    journalsIn(zoneDir, since),
    journalsIn(review, since),
    ...rounds.map((d) => journalsIn(path.join(review, d.name), since)),
  ]);
  return found.flat();
}

async function sessionJournals(root: string, since: Date): Promise<JournalRef[]> {
  const sessions = sessionsDir(root);
  const zones = (await listing(sessions)).filter((d) => d.isDirectory());
  return (await Promise.all(zones.map((zone) => zoneJournals(path.join(sessions, zone.name), since)))).flat();
}

/**
 * The journals of a project started at or after `since`, with those of every workspace Vise made in its cache (the
 * clone of a branch review, found a few folders down). Only directory listings; no journal is opened.
 */
export async function discover(root: string, since: Date): Promise<JournalRef[]> {
  const clones = await clonesIn(path.join(root, '.vise', 'cache'), CLONE_DEPTH, STORES);
  const found = await Promise.all([sessionJournals(root, since), ...clones.map((clone) => sessionJournals(clone, since))]);
  return found.flat();
}

const CLONE_DEPTH = 4;

// Folders of the cache that hold no workspace: the snapshot store (ProjectPaths.ObjectsDir in Vise), hundreds of
// folders of objects that every poll would list.
const STORES: ReadonlySet<string> = new Set(['objects']);
const NONE: ReadonlySet<string> = new Set();

// A workspace is a folder with .vise/sessions; its own insides (.git, .vise) are not searched further.
async function clonesIn(dir: string, depth: number, skip: ReadonlySet<string> = NONE): Promise<string[]> {
  if (depth === 0) return [];
  const subs = (await listing(dir))
    .filter((d) => d.isDirectory() && d.name !== '.git' && d.name !== '.vise' && !skip.has(d.name))
    .map((d) => path.join(dir, d.name));
  const found = await Promise.all(
    subs.map(async (sub) => ((await exists(path.join(sub, '.vise', 'sessions'))) ? [sub] : clonesIn(sub, depth - 1))),
  );
  return found.flat();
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
