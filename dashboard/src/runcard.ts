import fs from 'node:fs';
import path from 'node:path';
import { reportPath, sessionsDir } from './discover.js';
import { type JournalSummary, type RunEvent, applyEvent, newSummary, parseEvent } from './journal.js';
import { isBelow } from './paths.js';

const MAX_EVENTS = 5000;
const MAX_REPORT = 512 * 1024;
const SHORT = 200;

export interface RunCard {
  journal: string;
  summary: JournalSummary;
  events: { ts: string; type: string; detail: string }[];
  /** Events left out at the start of a long journal. */
  skipped: number;
  warnings: { ts: string; text: string }[];
  gates: { ts: string; gate: string; passed: boolean; feedback: string }[];
  switches: { ts: string; step: number; from: string; to: string; model: string; reason: string }[];
  report: string | null;
}

function realOrNull(p: string): string | null {
  try {
    return fs.realpathSync.native(p);
  } catch {
    return null;
  }
}

/**
 * The journal file a request may read: an existing .jsonl strictly below the sessions of a known project, links
 * resolved. Null for anything else.
 */
export function allowedJournal(requested: string, projectRoots: string[]): string | null {
  if (!requested || !path.isAbsolute(requested) || !requested.endsWith('.jsonl')) return null;
  const real = realOrNull(requested);
  if (!real) return null;
  for (const root of projectRoots) {
    const sessions = realOrNull(sessionsDir(root));
    if (sessions && isBelow(real, sessions)) return real;
  }
  return null;
}

const s = (v: unknown): string => (typeof v === 'string' ? v : v === undefined || v === null ? '' : String(v));
const short = (v: unknown, n = SHORT): string => {
  const t = s(v).replace(/\s+/g, ' ').trim();
  return t.length > n ? `${t.slice(0, n - 1)}…` : t;
};
const usd = (v: unknown): string => (typeof v === 'number' ? `$${v.toFixed(4)}` : '');

export function detail(e: RunEvent): string {
  switch (e.type) {
    case 'session':
      return `${s(e.mode)} on ${s(e.provider)} / ${s(e.model)}`;
    case 'response':
      return [
        `step ${s(e.step)}`,
        `in ${s(e.inputTokens)} cache ${s(e.cacheReadTokens)} out ${s(e.outputTokens)}`,
        usd(e.costUsd),
        e.servedBy ? `via ${s(e.servedBy)}` : '',
        `${s(e.modelMs)} ms`,
      ]
        .filter((x) => x)
        .join(', ');
    case 'tool_call':
      return `${s(e.tool)} ${short(e.input, 160)}`;
    case 'tool_result':
      return `${s(e.tool)} ${e.isError ? 'error' : 'ok'}, ${s(e.chars)} chars`;
    case 'warning':
    case 'note':
    case 'final':
      return short(e.text);
    case 'gate':
      return `${s(e.gate)} ${e.passed ? 'passed' : 'failed'}${e.feedback ? `: ${short(e.feedback)}` : ''}`;
    case 'runner_end':
      return `${s(e.status)}, ${Math.round(Number(e.wallMs) / 1000)} s, ${usd(e.costUsd)}`;
    case 'code_index':
      return `${s(e.tree)} ${s(e.source)}: ${s(e.files)} files, ${s(e.parsed)} parsed, ${s(e.ms)} ms`;
    case 'prompt_files':
      return `${s(e.part)}: ${Array.isArray(e.files) ? e.files.length : 0} files`;
    case 'seat':
      return `${s(e.provider)}#${s(e.seat)}, waited ${Math.round(Number(e.waitedMs) / 1000)} s`;
    case 'seat_wait':
      return `${s(e.provider)} (${s(e.seats)} seats), waiting ${Math.round(Number(e.waitedMs) / 1000)} s`;
    case 'provider_switch':
      return `${s(e.from)} -> ${s(e.to)} (${s(e.model)}) at step ${s(e.step)}: ${short(e.reason)}`;
    default:
      return '';
  }
}

export function readCard(journal: string): RunCard {
  const text = fs.readFileSync(journal, 'utf8');
  const summary = newSummary();
  const card: RunCard = { journal, summary, events: [], skipped: 0, warnings: [], gates: [], switches: [], report: null };
  const lines = text.split('\n');
  // The last piece has no newline yet: a line being written.
  lines.pop();
  for (const line of lines) {
    const e = parseEvent(line);
    if (!e) continue;
    applyEvent(summary, e);
    if (summary.unsupported) break;
    card.events.push({ ts: e.ts, type: e.type, detail: detail(e) });
    if (e.type === 'warning') card.warnings.push({ ts: e.ts, text: s(e.text) });
    if (e.type === 'gate') card.gates.push({ ts: e.ts, gate: s(e.gate), passed: e.passed === true, feedback: s(e.feedback) });
    if (e.type === 'provider_switch') {
      card.switches.push({ ts: e.ts, step: Number(e.step) || 0, from: s(e.from), to: s(e.to), model: s(e.model), reason: s(e.reason) });
    }
  }
  if (card.events.length > MAX_EVENTS) {
    card.skipped = card.events.length - MAX_EVENTS;
    card.events = card.events.slice(card.skipped);
  }
  card.report = readReport(reportPath(journal));
  return card;
}

function readReport(file: string): string | null {
  try {
    const fd = fs.openSync(file, 'r');
    try {
      const buf = Buffer.alloc(MAX_REPORT);
      const n = fs.readSync(fd, buf, 0, MAX_REPORT, 0);
      return buf.toString('utf8', 0, n);
    } finally {
      fs.closeSync(fd);
    }
  } catch {
    return null;
  }
}
