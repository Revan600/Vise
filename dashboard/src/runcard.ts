import fs from 'node:fs';
import path from 'node:path';
import { journalRef, listDirs, reportPath } from './discover.js';
import { EDIT_TOOLS, type JournalSummary, type RunEvent, applyEvent, newSummary, parseEvent } from './journal.js';
import { isBelow } from './paths.js';

const MAX_REPORT = 512 * 1024;
const MAX_DIFF = 512 * 1024;
const SHORT = 200;
const STAMPED = /^\d{8}-\d{6}\.jsonl$/;

function realOrNull(p: string): string | null {
  try {
    return fs.realpathSync.native(p);
  } catch {
    return null;
  }
}

// The sessions folder of a workspace that Vise made inside the project's cache (the clone of a review): the part of the
// path below the cache must reach a .vise/sessions folder of its own.
function inCloneSessions(real: string, cache: string): boolean {
  if (!isBelow(real, cache)) return false;
  const parts = path.relative(cache, real).split(/[\\/]/);
  for (let i = 1; i + 1 < parts.length; i++) {
    if (parts[i] === '.vise' && parts[i + 1] === 'sessions') return i + 2 < parts.length;
  }
  return false;
}

/**
 * An existing file strictly below the sessions of a known project, or below the sessions of a workspace Vise made in that
 * project's cache; links resolved; null otherwise.
 */
export function allowedFile(requested: string, projectRoots: string[]): string | null {
  if (!requested || !path.isAbsolute(requested)) return null;
  const real = realOrNull(requested);
  if (!real) return null;
  for (const root of projectRoots) {
    const sessions = realOrNull(path.join(root, '.vise', 'sessions'));
    if (sessions && isBelow(real, sessions)) return real;
    const cache = realOrNull(path.join(root, '.vise', 'cache'));
    if (cache && inCloneSessions(real, cache)) return real;
  }
  return null;
}

/** A journal a request may read: an allowed .jsonl. */
export function allowedJournal(requested: string, projectRoots: string[]): string | null {
  const file = requested.endsWith('.jsonl') ? allowedFile(requested, projectRoots) : null;
  try {
    return file && fs.statSync(file).isFile() ? file : null;
  } catch {
    return null;
  }
}

// A journal or transcript is read up to this much from its end: a longer one shows its newest part.
export const MAX_READ_BYTES = 32 * 1024 * 1024;

// The newest MAX_READ_BYTES of a file, from the first whole line in them.
function readTail(file: string): { text: string; cut: boolean } {
  const fd = fs.openSync(file, 'r');
  try {
    const size = fs.fstatSync(fd).size;
    const length = Math.min(size, MAX_READ_BYTES);
    const buf = Buffer.alloc(length);
    const got = fs.readSync(fd, buf, 0, length, size - length);
    let text = buf.toString('utf8', 0, got);
    if (size > length) text = text.slice(text.indexOf('\n') + 1);
    return { text, cut: size > length };
  } finally {
    fs.closeSync(fd);
  }
}

export interface KeyEvent {
  ts: string;
  step: number;
  kind: string;
  text: string;
}

export interface ReviewRound {
  journal: string;
  round: number;
  provider: string | null;
  status: string | null;
  steps: number;
  costUsd: number;
  gatesPassed: number;
  gatesFailed: number;
  /** First line of the reviewer's last answer. */
  verdict: string | null;
}

export interface RunCard {
  journal: string;
  zone: string;
  running: boolean;
  status: string;
  providerPath: string;
  summary: JournalSummary;
  timeline: KeyEvent[];
  warnings: { ts: string; text: string }[];
  gates: { ts: string; step: number; gate: string; passed: boolean; feedback: string }[];
  switches: { ts: string; step: number; from: string; to: string; model: string; reason: string }[];
  trims: { ts: string; step: number; results: number; promptTokens: number; freedTokens: number }[];
  compactions: {
    ts: string; step: number; promptTokens: number; tokensAfter: number; tailTurns: number; notesWords: number; notesFrom: string;
    attempts: number; costUsd: number; notes: string; state: string;
  }[];
  reviews: ReviewRound[];
  costBySteps: number[];
  diff: { text: string; bytes: number; truncated: boolean } | null;
  report: string | null;
  /** The run's conversation from its transcript; null when the run wrote none (an older Vise). */
  transcript: Transcript | null;
}

export interface TranscriptBlock {
  type: string;
  text?: string;
  name?: string;
  input?: string;
  error?: boolean;
  /** The text's length when it was cut. */
  chars?: number;
}

export interface Transcript {
  messages: { role: string; blocks: TranscriptBlock[] }[];
  /** Messages left out at the start of a long conversation. */
  skipped: number;
}

const MAX_MESSAGES = 400;
const MAX_BLOCK = 8_000;

function cut(text: string): { text: string; chars?: number } {
  return text.length > MAX_BLOCK ? { text: text.slice(0, MAX_BLOCK), chars: text.length } : { text };
}

/** The transcript next to a journal (<stamp>.transcript.jsonl), long texts cut, the newest messages kept. */
export function readTranscript(file: string): Transcript | null {
  let raw: string;
  try {
    raw = readTail(file).text;
  } catch {
    return null;
  }
  const lines = raw.split('\n');
  lines.pop();
  const messages: Transcript['messages'] = [];
  // After a compaction's boundary: its first message is new, then this many repeat messages shown above.
  let repeated = 0;
  let first = false;
  for (const line of lines) {
    let m: { role?: unknown; content?: unknown; compaction?: { tail?: unknown } };
    try {
      m = JSON.parse(line);
    } catch {
      continue;
    }
    if (m.compaction && typeof m.compaction === 'object') {
      repeated = n(m.compaction.tail);
      first = true;
      messages.push({ role: 'compaction', blocks: [{ type: 'text', text: `The context was compacted: the run goes on from the message below (the task, the state and the notes) and the last ${repeated} message(s) above.` }] });
      continue;
    }
    if (first) first = false;
    else if (repeated > 0) {
      repeated--;
      continue;
    }
    const blocks: TranscriptBlock[] = [];
    for (const b of Array.isArray(m.content) ? m.content : []) {
      const type = s(b?.type);
      if (type === 'text' || type === 'thinking') blocks.push({ type, ...cut(s(b.text)) });
      else if (type === 'tool_use') blocks.push({ type, name: s(b.name), input: JSON.stringify(b.input ?? {}).slice(0, MAX_BLOCK) });
      else if (type === 'tool_result') blocks.push({ type, error: b.error === true, ...cut(s(b.content)) });
    }
    messages.push({ role: s(m.role), blocks });
  }
  const skipped = Math.max(0, messages.length - MAX_MESSAGES);
  return { messages: messages.slice(skipped), skipped };
}

const s = (v: unknown): string => (typeof v === 'string' ? v : v === undefined || v === null ? '' : String(v));
const n = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) ? v : 0);
const short = (v: unknown, max = SHORT): string => {
  const t = s(v).replace(/\s+/g, ' ').trim();
  return t.length > max ? `${t.slice(0, max - 1)}…` : t;
};

function readEvents(journal: string): RunEvent[] {
  const lines = readTail(journal).text.split('\n');
  // The last piece has no newline yet: a line being written.
  lines.pop();
  const out: RunEvent[] = [];
  for (const line of lines) {
    const e = parseEvent(line);
    if (e) out.push(e);
  }
  return out;
}

function readCapped(file: string, max: number): { text: string; bytes: number; truncated: boolean } | null {
  try {
    const fd = fs.openSync(file, 'r');
    try {
      const bytes = fs.fstatSync(fd).size;
      const buf = Buffer.alloc(Math.min(bytes, max));
      const got = fs.readSync(fd, buf, 0, buf.length, 0);
      return { text: buf.toString('utf8', 0, got), bytes, truncated: bytes > max };
    } finally {
      fs.closeSync(fd);
    }
  } catch {
    return null;
  }
}

export function statusOf(summary: JournalSummary, running: boolean): string {
  if (summary.unsupported) return 'unsupported format';
  if (summary.end) return summary.end.status;
  return running ? 'running' : 'silent';
}

/** "a -> b at step 17 -> c at step 30". */
export function providerPathText(summary: JournalSummary): string {
  return summary.providerPath.map((p, i) => (i === 0 ? p.provider : `${p.provider} at step ${p.step}`)).join(' -> ');
}

function keyEvent(e: RunEvent, summary: JournalSummary, firstEdit: { seen: boolean }): KeyEvent | null {
  const at = (kind: string, text: string, step = n(e.step)): KeyEvent => ({ ts: e.ts, step, kind, text });
  switch (e.type) {
    case 'session':
      return at('start', `${s(e.mode)} on ${s(e.provider)} / ${s(e.model)}`, 0);
    case 'note':
      return at('note', short(e.text), summary.steps);
    case 'tool_call':
      if (s(e.tool) === 'run_tests') return at('tests', `run_tests ${short(e.input, 120)}`);
      if (!firstEdit.seen && EDIT_TOOLS.has(s(e.tool))) {
        firstEdit.seen = true;
        return at('first edit', `${s(e.tool)} ${short(e.input, 120)}`);
      }
      return null;
    case 'gate':
      return at(e.passed ? 'gate passed' : 'gate failed', `${s(e.gate)}${e.feedback ? `: ${short(e.feedback)}` : ''}`, summary.steps);
    case 'provider_switch':
      return at('switch', `${s(e.from)} -> ${s(e.to)} (${s(e.model)}): ${short(e.reason)}`);
    case 'context_trim':
      return at('trim', `${n(e.results)} results stubbed, prompt ${n(e.promptTokens)} tokens, about ${n(e.freedTokens)} freed`);
    case 'context_compact':
      return at('compact', `prompt ${n(e.promptTokens)} tokens, about ${n(e.tokensAfter)} after; ${n(e.notesWords)} words of notes, last ${n(e.tailTurns)} turn(s) kept`);
    case 'seat_wait':
      return at('seat wait', `${s(e.provider)} (${n(e.seats)} seats), waiting ${Math.round(n(e.waitedMs) / 1000)} s`, summary.steps);
    case 'warning':
      return at('warning', short(e.text), summary.steps);
    case 'final':
      return at('final', short(e.text), summary.steps);
    case 'runner_end':
      return at('end', `${s(e.status)}, ${Math.round(n(e.wallMs) / 1000)} s`, summary.steps);
    default:
      return null;
  }
}

/** The reviewer journals of a run: review/round-<n> journals of its session between its start and the next run's. */
function reviewJournals(journal: string): string[] {
  const ref = journalRef(journal);
  if (!ref || ref.round !== null) return [];
  const stamped = (dir: string): string[] => {
    try {
      return fs.readdirSync(dir).filter((f) => STAMPED.test(f));
    } catch {
      return [];
    }
  };
  const stampOf = (f: string) => f.slice(0, -'.jsonl'.length);
  const review = path.join(ref.sessionDir, 'review');
  const next = [...stamped(ref.sessionDir), ...stamped(review)]
    .map(stampOf)
    .filter((st) => st > ref.stamp)
    .sort()[0];
  const out: { file: string; stamp: string }[] = [];
  for (const round of listDirs(review)) {
    if (!/^round-\d+$/.test(round)) continue;
    for (const f of stamped(path.join(review, round))) {
      const st = stampOf(f);
      if (st >= ref.stamp && (next === undefined || st < next)) out.push({ file: path.join(review, round, f), stamp: st });
    }
  }
  return out.sort((a, b) => (a.stamp < b.stamp ? -1 : a.stamp > b.stamp ? 1 : 0)).map((x) => x.file);
}

function reviewRound(journal: string): ReviewRound {
  const summary = newSummary();
  let passed = 0;
  let failed = 0;
  let verdict: string | null = null;
  for (const e of readEvents(journal)) {
    applyEvent(summary, e);
    if (e.type === 'gate') {
      if (e.passed === true) passed++;
      else failed++;
    }
    if (e.type === 'final') verdict = short(s(e.text).split('\n').find((l) => l.trim().length > 0) ?? '');
  }
  return {
    journal,
    round: journalRef(journal)?.round ?? 0,
    provider: summary.provider,
    status: summary.end?.status ?? null,
    steps: summary.steps,
    costUsd: summary.costUsd,
    gatesPassed: passed,
    gatesFailed: failed,
    verdict,
  };
}

/** Everything the card of a run shows. `allowed` checks each further file it reads (diff, report, reviewers). */
export function readCard(journal: string, running: boolean, allowed: (file: string) => string | null): RunCard {
  const ref = journalRef(journal);
  const summary = newSummary();
  const firstEdit = { seen: false };
  const card: RunCard = {
    journal,
    zone: ref?.zone ?? '',
    running: false,
    status: '',
    providerPath: '',
    summary,
    timeline: [],
    warnings: [],
    gates: [],
    switches: [],
    trims: [],
    compactions: [],
    reviews: [],
    costBySteps: [],
    diff: null,
    report: null,
    transcript: null,
  };
  for (const e of readEvents(journal)) {
    applyEvent(summary, e);
    if (summary.unsupported) break;
    const k = keyEvent(e, summary, firstEdit);
    if (k) card.timeline.push(k);
    switch (e.type) {
      case 'response':
        card.costBySteps.push(n(e.costUsd));
        break;
      case 'warning':
        card.warnings.push({ ts: e.ts, text: s(e.text) });
        break;
      case 'gate':
        card.gates.push({ ts: e.ts, step: summary.steps, gate: s(e.gate), passed: e.passed === true, feedback: s(e.feedback) });
        break;
      case 'provider_switch':
        card.switches.push({ ts: e.ts, step: n(e.step), from: s(e.from), to: s(e.to), model: s(e.model), reason: s(e.reason) });
        break;
      case 'context_trim':
        card.trims.push({ ts: e.ts, step: n(e.step), results: n(e.results), promptTokens: n(e.promptTokens), freedTokens: n(e.freedTokens) });
        break;
      case 'context_compact':
        card.compactions.push({
          ts: e.ts, step: n(e.step), promptTokens: n(e.promptTokens), tokensAfter: n(e.tokensAfter), tailTurns: n(e.tailTurns), notesWords: n(e.notesWords),
          notesFrom: s(e.notesFrom), attempts: n(e.attempts), costUsd: n(e.costUsd), notes: s(e.notes), state: s(e.state),
        });
        break;
    }
  }
  card.running = running && !summary.end && !summary.unsupported;
  card.status = statusOf(summary, card.running);
  card.providerPath = providerPathText(summary);

  const transcript = allowed(journal.replace(/\.jsonl$/, '.transcript.jsonl'));
  card.transcript = transcript ? readTranscript(transcript) : null;
  const report = allowed(reportPath(journal));
  card.report = report ? (readCapped(report, MAX_REPORT)?.text ?? null) : null;
  if (ref) {
    const diff = allowed(path.join(ref.sessionDir, 'changes.diff'));
    card.diff = diff ? readCapped(diff, MAX_DIFF) : null;
    for (const r of reviewJournals(journal)) {
      const ok = allowed(r);
      if (ok) card.reviews.push(reviewRound(ok));
    }
  }
  return card;
}
