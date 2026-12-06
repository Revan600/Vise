import fs from 'node:fs';
import path from 'node:path';
import { benchDirs, latestJournal, listDirs } from './discover.js';
import { JournalTracker } from './journal.js';
import { errorCode, isBelow } from './paths.js';

// The reviewer bench and A/B runs of a project, scored the way src/Vise.Bench/Review/ReviewScore.cs and
// src/Vise.Bench/Ab/AbReport.cs score them.

export interface MustFind {
  class: string;
  what: string;
  pattern: string;
}

export interface BenchEntry {
  name: string;
  must: MustFind[];
  clean: boolean;
  falseAlarm: string | null;
}

export interface Finding {
  number: string;
  class: string;
  rest: string;
}

export type CellKind = 'found' | 'partial' | 'missed' | 'no-review' | 'no-output' | 'clean' | 'flagged' | 'reviewed';

/** One out-<entry>-<provider>.txt as scored. */
export interface Scored {
  entry: string;
  provider: string;
  kind: CellKind;
  found: number;
  total: number;
  /** Why no review came back, for NO REVIEW. */
  why: string | null;
  findings: number;
  extras: number;
  costUsd: number;
  hits: { class: string; what: string; hit: string | null; patternError: string | null }[];
}

export interface LabelTotals {
  provider: string;
  reviewed: number;
  noReview: number;
  found: number;
  total: number;
  flagged: number;
  clean: number;
  extras: number;
  costUsd: number;
}

export interface AbRun {
  zone: string;
  arm: string;
  task: string;
  journal: string;
  status: string;
  steps: number;
  costUsd: number;
  modelMin: number;
}

export interface AbArm {
  arm: string;
  runs: number;
  ok: number;
  meanSteps: number;
  meanCostUsd: number;
  meanModelMin: number;
}

export interface LabelView {
  label: string;
  totals: LabelTotals[];
  outputs: Scored[];
  ab: { runs: AbRun[]; arms: AbArm[] } | null;
}

export interface ProjectBench {
  root: string;
  /** Null: no entries.json; entries are then not known and nothing is scored against must-finds. */
  entries: string[] | null;
  entriesError: string | null;
  labels: LabelView[];
  /** Entry by label (and provider, when a label has several): found / missed / no review. */
  matrix: { columns: string[]; rows: { entry: string; cells: (Scored | null)[] }[] };
}

const VERDICT = /^REVIEW: (\S+)/m;
const ERROR_WHY = /^REVIEW: error - (.+)$/m;
const FINDINGS = /^ {2}(?:OPEN )?FINDING (\d+) \(class (\w)\) (.+)$/gm;
const USD = /USD ([\d.]+)/m;
const CELLS_FILE = 'ab-cells.tsv';

export function parseEntries(text: string): BenchEntry[] {
  const json = JSON.parse(text) as { entries?: unknown };
  if (!Array.isArray(json?.entries)) throw new Error('no "entries" array');
  const str = (v: unknown): string | null => (v === undefined || v === null ? null : String(v));
  return json.entries
    .filter((e): e is Record<string, unknown> => typeof e === 'object' && e !== null && !Array.isArray(e))
    .map((e) => {
      const name = str(e.name);
      if (name === null) throw new Error('an entry without a name');
      const must = (Array.isArray(e.must) ? e.must : [])
        .filter((m): m is Record<string, unknown> => typeof m === 'object' && m !== null && !Array.isArray(m))
        .map((m) => {
          const pattern = str(m.pattern);
          if (pattern === null) throw new Error('a must without a pattern');
          return { class: str(m.class) ?? '?', what: str(m.what) ?? '', pattern };
        });
      return { name, must, clean: e.clean === true, falseAlarm: str(e.falseAlarm) };
    });
}

function blind(pattern: string): RegExp {
  return new RegExp(pattern, 'i');
}

/** Scores one review summary against its entry; null entry: no entries.json, findings are only counted. */
export function scoreOutput(output: string, entryName: string, provider: string, entry: BenchEntry | null): Scored {
  const text = output.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  const base: Scored = { entry: entryName, provider, kind: 'reviewed', found: 0, total: 0, why: null, findings: 0, extras: 0, costUsd: 0, hits: [] };
  const verdict = VERDICT.exec(text);
  if (!verdict || verdict[1] === 'error') {
    const why = ERROR_WHY.exec(text);
    return { ...base, kind: 'no-review', why: why ? why[1].slice(0, 150) : null };
  }
  const findings: Finding[] = [...text.matchAll(FINDINGS)].map((m) => ({ number: m[1], class: m[2], rest: m[3] }));
  const money = USD.exec(text);
  const scored: Scored = { ...base, findings: findings.length, costUsd: money ? Number.parseFloat(money[1]) || 0 : 0 };
  if (!entry) return { ...scored, extras: findings.length };
  if (entry.clean) {
    let flagged = false;
    try {
      const alarm = blind(entry.falseAlarm ?? '.');
      flagged = findings.some((f) => alarm.test(f.rest));
    } catch {
      flagged = false;
    }
    return { ...scored, kind: flagged ? 'flagged' : 'clean' };
  }
  const hitSet = new Set<Finding>();
  for (const must of entry.must) {
    let hit: Finding | undefined;
    let patternError: string | null = null;
    try {
      const re = blind(must.pattern);
      hit = findings.find((f) => re.test(f.rest));
    } catch (e) {
      patternError = e instanceof Error ? e.message : String(e);
    }
    if (hit) hitSet.add(hit);
    scored.hits.push({ class: must.class, what: must.what, hit: hit ? `${hit.number} (${hit.class}) ${hit.rest.slice(0, 230)}` : null, patternError });
  }
  scored.total = entry.must.length;
  scored.found = scored.hits.filter((h) => h.hit !== null).length;
  scored.extras = findings.filter((f) => !hitSet.has(f)).length;
  scored.kind = scored.total === 0 ? 'reviewed' : scored.found === scored.total ? 'found' : scored.found === 0 ? 'missed' : 'partial';
  return scored;
}

/** Reads the bench of the known projects; small files are parsed again only when they change. */
export class BenchReader {
  private readonly texts = new Map<string, { stamp: string; text: string }>();
  private readonly tracker = new JournalTracker();

  // The .vise of the project being read; a file whose real path leaves it (a link) is not read.
  private vise: string | null = null;

  private inside(file: string): boolean {
    try {
      return this.vise !== null && isBelow(fs.realpathSync.native(file), this.vise);
    } catch {
      // Missing: the caller sees it as missing.
      return true;
    }
  }

  read(roots: string[]): ProjectBench[] {
    const out: ProjectBench[] = [];
    const seen = new Set<string>();
    const journals = new Set<string>();
    for (const root of roots) {
      try {
        this.vise = fs.realpathSync.native(path.join(root, '.vise'));
      } catch {
        continue;
      }
      const b = this.project(root, seen, journals);
      if (b) out.push(b);
    }
    for (const f of this.texts.keys()) if (!seen.has(f)) this.texts.delete(f);
    this.tracker.keepOnly(journals);
    return out;
  }

  private text(file: string, seen: Set<string>): string | null {
    if (!this.inside(file)) return null;
    let st: fs.Stats;
    try {
      st = fs.statSync(file);
    } catch (e) {
      if (errorCode(e) !== 'ENOENT' && this.texts.has(file)) seen.add(file);
      return this.texts.get(file)?.text ?? null;
    }
    seen.add(file);
    const stamp = `${st.mtimeMs}:${st.size}`;
    const cached = this.texts.get(file);
    if (cached && cached.stamp === stamp) return cached.text;
    try {
      // A byte order mark stays a character, as ReviewScore reads it.
      const text = fs.readFileSync(file).toString('utf8');
      this.texts.set(file, { stamp, text });
      return text;
    } catch {
      return cached?.text ?? null;
    }
  }

  private project(root: string, seen: Set<string>, journals: Set<string>): ProjectBench | null {
    const dirs = benchDirs(root);
    const entriesText = this.text(dirs.entries, seen);
    let entries: BenchEntry[] | null = null;
    let entriesError: string | null = null;
    if (entriesText !== null) {
      try {
        entries = parseEntries(entriesText);
      } catch (e) {
        entriesError = e instanceof Error ? e.message : String(e);
      }
    }
    const labels = listDirs(dirs.runs).map((label) => this.label(path.join(dirs.runs, label), label, entries, seen, journals));
    if (labels.length === 0 && entriesText === null) return null;
    return { root, entries: entries?.map((e) => e.name) ?? null, entriesError, labels, matrix: matrix(entries, labels) };
  }

  private label(folder: string, label: string, entries: BenchEntry[] | null, seen: Set<string>, journals: Set<string>): LabelView {
    let files: string[];
    try {
      files = fs
        .readdirSync(folder, { withFileTypes: true })
        .filter((d) => d.isFile())
        .map((d) => d.name);
    } catch {
      files = [];
    }
    const outputs: Scored[] = [];
    if (entries) {
      // The provider is what follows a known entry's name, as ReviewScore finds it.
      const providers = new Set<string>();
      for (const f of files) {
        for (const e of entries) {
          const prefix = `out-${e.name}-`;
          if (f.startsWith(prefix) && f.endsWith('.txt') && f.length >= prefix.length + 4) providers.add(f.slice(prefix.length, -4));
        }
      }
      for (const provider of [...providers].sort(ordinal)) {
        for (const e of entries) {
          const text = this.text(path.join(folder, `out-${e.name}-${provider}.txt`), seen);
          outputs.push(text === null ? noOutput(e.name, provider) : scoreOutput(text, e.name, provider, e));
        }
      }
    } else {
      for (const f of files.sort(ordinal)) {
        if (!f.startsWith('out-') || !f.endsWith('.txt')) continue;
        const text = this.text(path.join(folder, f), seen);
        if (text !== null) outputs.push(scoreOutput(text, f.slice(4, -4), '', null));
      }
    }
    return { label, totals: totals(outputs), outputs, ab: this.ab(path.join(folder, 'ab'), seen, journals) };
  }

  private ab(folder: string, seen: Set<string>, journals: Set<string>): LabelView['ab'] {
    const cells = this.text(path.join(folder, CELLS_FILE), seen);
    if (cells === null) return null;
    const runs: AbRun[] = [];
    for (const line of cells.split(/\r?\n/)) {
      const [zone, arm, task] = line.split('\t');
      if (zone === undefined || arm === undefined) continue;
      const journal = latestJournal(path.join(folder, zone, '.vise', 'sessions', zone));
      if (!journal || !this.inside(journal)) continue;
      journals.add(journal);
      const s = this.tracker.read(journal);
      if (!s) continue;
      runs.push({
        zone,
        arm,
        task: task ?? '',
        journal,
        status: s.lastEndStatus ?? 'running',
        steps: s.steps,
        costUsd: s.costUsd,
        modelMin: s.modelMs / 60_000,
      });
    }
    runs.sort((a, b) => ordinal(a.zone, b.zone));
    const byArm = new Map<string, AbRun[]>();
    for (const r of runs) byArm.set(r.arm, [...(byArm.get(r.arm) ?? []), r]);
    const mean = (xs: AbRun[], f: (r: AbRun) => number) => xs.reduce((a, r) => a + f(r), 0) / xs.length;
    const arms = [...byArm.keys()].sort(ordinal).map((arm) => {
      const xs = byArm.get(arm)!;
      return {
        arm,
        runs: xs.length,
        ok: xs.filter((r) => r.status === 'ok').length,
        meanSteps: mean(xs, (r) => r.steps),
        meanCostUsd: mean(xs, (r) => r.costUsd),
        meanModelMin: mean(xs, (r) => r.modelMin),
      };
    });
    return { runs, arms };
  }
}

function ordinal(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

function noOutput(entry: string, provider: string): Scored {
  return { entry, provider, kind: 'no-output', found: 0, total: 0, why: null, findings: 0, extras: 0, costUsd: 0, hits: [] };
}

function totals(outputs: Scored[]): LabelTotals[] {
  const by = new Map<string, LabelTotals>();
  for (const o of outputs) {
    let t = by.get(o.provider);
    if (!t) {
      t = { provider: o.provider, reviewed: 0, noReview: 0, found: 0, total: 0, flagged: 0, clean: 0, extras: 0, costUsd: 0 };
      by.set(o.provider, t);
    }
    if (o.kind === 'no-output') continue;
    if (o.kind === 'no-review') {
      t.noReview++;
      continue;
    }
    t.reviewed++;
    t.found += o.found;
    t.total += o.total;
    t.extras += o.extras;
    t.costUsd += o.costUsd;
    if (o.kind === 'clean' || o.kind === 'flagged') t.clean++;
    if (o.kind === 'flagged') t.flagged++;
  }
  return [...by.values()];
}

function matrix(entries: BenchEntry[] | null, labels: LabelView[]): ProjectBench['matrix'] {
  const columns: { name: string; label: LabelView; provider: string }[] = [];
  for (const l of labels) {
    const providers = l.totals.map((t) => t.provider);
    for (const p of providers) columns.push({ name: providers.length > 1 ? `${l.label}/${p}` : l.label, label: l, provider: p });
  }
  const names = entries ? entries.map((e) => e.name) : [...new Set(labels.flatMap((l) => l.outputs.map((o) => o.entry)))].sort(ordinal);
  return {
    columns: columns.map((c) => c.name),
    rows: names.map((entry) => ({
      entry,
      cells: columns.map((c) => c.label.outputs.find((o) => o.entry === entry && o.provider === c.provider) ?? null),
    })),
  };
}
