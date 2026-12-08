import fs from 'node:fs';
import { errorCode } from './paths.js';

// The event journal, as src/Vise.Contracts/Events/RunEvent.cs describes it.

export const JOURNAL_SCHEMA = 1;

export const KNOWN_TYPES = new Set([
  'session',
  'response',
  'tool_call',
  'tool_result',
  'warning',
  'note',
  'final',
  'gate',
  'runner_end',
  'code_index',
  'prompt_files',
  'seat',
  'seat_wait',
  'provider_switch',
  'context_trim',
  'context_compact',
]);

/** Tools that change the work; the first call of one is the run's first edit. */
export const EDIT_TOOLS = new Set(['edit', 'write', 'replace_in_files', 'delete', 'rename', 'restore']);

export type RunEvent = { type: string; ts: string } & Record<string, unknown>;

export interface Tokens {
  input: number;
  cacheRead: number;
  cacheWrite: number;
  output: number;
}

export interface JournalSummary {
  /** Why the journal cannot be read (a schema this reader does not know), or null. */
  unsupported: string | null;
  zone: string | null;
  mode: string | null;
  provider: string | null;
  model: string | null;
  servedBy: string | null;
  firstTs: string | null;
  lastTs: string | null;
  lastType: string | null;
  lastTool: string | null;
  lastSeatProvider: string | null;
  lastGatePassed: boolean | null;
  steps: number;
  costUsd: number;
  tokens: Tokens;
  /** Cost and steps by the provider that served them. */
  byProvider: Record<string, { costUsd: number; steps: number; tokens: Tokens }>;
  end: { status: string; wallMs: number; ts: string } | null;
  /** Status of the last runner_end anywhere in the journal. */
  lastEndStatus: string | null;
  warnings: number;
  switches: number;
  modelMs: number;
  /** Prompt size of each step: input + cache read + cache write tokens of its response. */
  prompts: number[];
  trims: { step: number; freed: number }[];
  /** Compactions: the step before which each ran, the prompt that started it and about how big the compacted one is. */
  compactions: { step: number; before: number; after: number }[];
  /** The providers in order and the step each took over at (0 before the first request). */
  providerPath: { provider: string; step: number }[];
  /** The seat taken last, null when the run has none on its current provider. */
  seat: { provider: string; seat: number } | null;
  firstEditStep: number | null;
}

export function newSummary(): JournalSummary {
  return {
    unsupported: null,
    zone: null,
    mode: null,
    provider: null,
    model: null,
    servedBy: null,
    firstTs: null,
    lastTs: null,
    lastType: null,
    lastTool: null,
    lastSeatProvider: null,
    lastGatePassed: null,
    steps: 0,
    costUsd: 0,
    tokens: { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 },
    // No prototype: a provider named "constructor" or "__proto__" is a provider like any other.
    byProvider: Object.create(null) as JournalSummary['byProvider'],
    end: null,
    lastEndStatus: null,
    warnings: 0,
    switches: 0,
    modelMs: 0,
    prompts: [],
    trims: [],
    compactions: [],
    providerPath: [],
    seat: null,
    firstEditStep: null,
  };
}

const str = (v: unknown): string | null => (typeof v === 'string' ? v : null);
const num = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) ? v : 0);

/** Parses one journal line; null for a line that is not an event of a known type. */
export function parseEvent(line: string): RunEvent | null {
  if (line.trim().length === 0) return null;
  let e: unknown;
  try {
    e = JSON.parse(line);
  } catch {
    return null;
  }
  if (typeof e !== 'object' || e === null) return null;
  const ev = e as Record<string, unknown>;
  if (typeof ev.type !== 'string' || !KNOWN_TYPES.has(ev.type) || typeof ev.ts !== 'string') return null;
  return ev as RunEvent;
}

export function applyEvent(s: JournalSummary, e: RunEvent): void {
  if (s.unsupported) return;
  if (e.type === 'session') {
    if (e.schema !== JOURNAL_SCHEMA) {
      s.unsupported = `journal schema ${String(e.schema)}`;
      return;
    }
    s.zone = str(e.zone);
    s.mode = str(e.mode);
    s.provider = str(e.provider);
    s.model = str(e.model);
    if (s.provider && s.providerPath.length === 0) s.providerPath.push({ provider: s.provider, step: 0 });
  }
  s.firstTs ??= e.ts;
  s.lastTs = e.ts;
  s.lastType = e.type;
  s.end = null;
  switch (e.type) {
    case 'response': {
      const cost = num(e.costUsd);
      s.steps++;
      s.costUsd += cost;
      s.tokens.input += num(e.inputTokens);
      s.tokens.cacheRead += num(e.cacheReadTokens);
      s.tokens.cacheWrite += num(e.cacheWriteTokens);
      s.tokens.output += num(e.outputTokens);
      s.servedBy = str(e.servedBy);
      s.modelMs += num(e.modelMs);
      s.prompts.push(num(e.inputTokens) + num(e.cacheReadTokens) + num(e.cacheWriteTokens));
      const p = (s.byProvider[s.provider ?? '?'] ??= { costUsd: 0, steps: 0, tokens: { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 } });
      p.costUsd += cost;
      p.steps++;
      p.tokens.input += num(e.inputTokens);
      p.tokens.cacheRead += num(e.cacheReadTokens);
      p.tokens.cacheWrite += num(e.cacheWriteTokens);
      p.tokens.output += num(e.outputTokens);
      break;
    }
    case 'tool_call':
      s.lastTool = str(e.tool);
      if (s.firstEditStep === null && s.lastTool !== null && EDIT_TOOLS.has(s.lastTool)) s.firstEditStep = num(e.step);
      break;
    case 'seat':
      s.seat = { provider: str(e.provider) ?? '?', seat: num(e.seat) };
      break;
    // Given back while the run is in its gates; a 'seat' comes again with its next request.
    case 'seat_free':
      s.seat = null;
      break;
    case 'context_trim':
      s.trims.push({ step: num(e.step), freed: num(e.freedTokens) });
      break;
    // The notes request is no step, but the run pays for it.
    case 'context_compact': {
      s.compactions.push({ step: num(e.step), before: num(e.promptTokens), after: num(e.tokensAfter) });
      const cost = num(e.costUsd);
      s.costUsd += cost;
      (s.byProvider[s.provider ?? '?'] ??= { costUsd: 0, steps: 0, tokens: { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 } }).costUsd += cost;
      break;
    }
    case 'seat_wait':
      s.lastSeatProvider = str(e.provider);
      break;
    case 'gate':
      s.lastGatePassed = e.passed === true;
      break;
    case 'warning':
      s.warnings++;
      break;
    case 'provider_switch':
      s.switches++;
      s.provider = str(e.to) ?? s.provider;
      s.model = str(e.model) ?? s.model;
      s.servedBy = null;
      s.seat = null;
      s.providerPath.push({ provider: s.provider ?? '?', step: num(e.step) });
      break;
    case 'runner_end':
      s.end = { status: str(e.status) ?? '?', wallMs: num(e.wallMs), ts: e.ts };
      s.lastEndStatus = s.end.status;
      break;
  }
}

/** What a live run is doing, from its last event. */
export function doing(s: JournalSummary): string {
  switch (s.lastType) {
    case 'tool_call':
      return `running ${s.lastTool ?? 'a tool'}`;
    case 'seat_wait':
      return `waiting for a seat${s.lastSeatProvider ? ` (${s.lastSeatProvider})` : ''}`;
    case 'final':
      return 'in the gates';
    case 'gate':
      return s.lastGatePassed ? 'in the gates' : 'waiting for the model';
    case 'response':
      return 'handling the reply';
    default:
      return 'waiting for the model';
  }
}

interface Tracked {
  offset: number;
  rest: Buffer;
  size: number;
  mtimeMs: number;
  summary: JournalSummary;
}

/**
 * Keeps a summary per journal and reads only the bytes appended since the last call; a partial last line waits for
 * its newline. A journal that got shorter is read again from the start.
 */
export class JournalTracker {
  private readonly files = new Map<string, Tracked>();
  /** Bytes read from journals so far; lets tests check that reading is incremental. */
  bytesRead = 0;

  read(file: string): JournalSummary | null {
    let t = this.files.get(file);
    let st: fs.Stats;
    try {
      st = fs.statSync(file);
    } catch (e) {
      if (errorCode(e) === 'ENOENT') this.files.delete(file);
      return t?.summary ?? null;
    }
    if (t && st.size === t.size && st.mtimeMs === t.mtimeMs) return t.summary;
    if (!t || st.size < t.offset + t.rest.length) {
      t = { offset: 0, rest: Buffer.alloc(0), size: 0, mtimeMs: 0, summary: newSummary() };
      this.files.set(file, t);
    }
    const start = t.offset + t.rest.length;
    const length = st.size - start;
    let chunk: Buffer;
    try {
      chunk = readRange(file, start, length);
    } catch {
      return t.summary;
    }
    this.bytesRead += chunk.length;
    const data = t.rest.length > 0 ? Buffer.concat([t.rest, chunk]) : chunk;
    let from = 0;
    for (let nl = data.indexOf(0x0a, from); nl >= 0; nl = data.indexOf(0x0a, from)) {
      const e = parseEvent(data.toString('utf8', from, nl));
      if (e) applyEvent(t.summary, e);
      from = nl + 1;
    }
    t.offset += from;
    t.rest = Buffer.from(data.subarray(from));
    t.size = start + chunk.length;
    t.mtimeMs = st.mtimeMs;
    return t.summary;
  }

  /** The summary of a journal read before whose last event is runner_end, without looking at the file; else null. */
  ended(file: string): JournalSummary | null {
    const s = this.files.get(file)?.summary;
    return s?.end ? s : null;
  }

  /** Forgets journals that are no longer shown. */
  keepOnly(files: Set<string>): void {
    for (const f of this.files.keys()) {
      if (!files.has(f)) this.files.delete(f);
    }
  }

  get size(): number {
    return this.files.size;
  }
}

function readRange(file: string, start: number, length: number): Buffer {
  if (length <= 0) return Buffer.alloc(0);
  const fd = fs.openSync(file, 'r');
  try {
    const buf = Buffer.alloc(length);
    let got = 0;
    while (got < length) {
      const n = fs.readSync(fd, buf, got, length - got, start + got);
      if (n === 0) break;
      got += n;
    }
    return got === length ? buf : buf.subarray(0, got);
  } finally {
    fs.closeSync(fd);
  }
}
