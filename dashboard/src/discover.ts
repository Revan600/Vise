import fs from 'node:fs';
import path from 'node:path';

// Journals live at <root>/.vise/sessions/<zone>/<yyyyMMdd-HHmmss>.jsonl, a reviewer's at
// <root>/.vise/sessions/<zone>/review/round-<n>/<stamp>.jsonl. Other .jsonl files there are not journals.
const STAMP = /^(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})\.jsonl$/;
const ROUND = /^round-(\d+)$/;

export interface JournalRef {
  path: string;
  /** Project root, or '' when the path is not under a project's sessions. */
  project: string;
  zone: string;
  /** Review round for a reviewer's journal, null for a run. */
  round: number | null;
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
  const r = ROUND.exec(path.basename(dir));
  if (r && path.basename(path.dirname(dir)) === 'review') {
    round = Number(r[1]);
    dir = path.dirname(path.dirname(dir));
  }
  const sessions = path.dirname(dir);
  const vise = path.dirname(sessions);
  const project =
    path.basename(sessions) === 'sessions' && path.basename(vise) === '.vise' ? path.dirname(vise) : '';
  return { path: full, project, zone: path.basename(dir), round, stamp: path.basename(full, '.jsonl'), started };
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

/** The journals of a project started at or after `since`. Only directory listings; no journal is opened. */
export function discover(root: string, since: Date): JournalRef[] {
  const out: JournalRef[] = [];
  const sessions = sessionsDir(root);
  for (const zone of names(sessions)) {
    if (!zone.isDirectory()) continue;
    const zoneDir = path.join(sessions, zone.name);
    journalsIn(zoneDir, since, out);
    const review = path.join(zoneDir, 'review');
    for (const round of names(review)) {
      if (round.isDirectory() && ROUND.test(round.name)) journalsIn(path.join(review, round.name), since, out);
    }
  }
  return out;
}

/** The final report next to a journal, written when the run ended. */
export function reportPath(journal: string): string {
  return journal.replace(/\.jsonl$/, '.md');
}
