// Parsers of the files in the Vise home, as src/Vise.Contracts/Host/HostFiles.cs describes them.

export const RUN_HEADER = 'vise-run 1';
export const SEAT_HEADER = 'vise-seat 1';
export const HEALTH_MAGIC = 0x544c4856;
export const HEALTH_VERSION = 1;
export const PROJECTS_VERSION = 1;
export const RATE_MAGIC = 0x54415256;
export const RATE_VERSION = 1;

/** A file whose header or version this reader does not know; shown as such, never guessed. */
export class UnsupportedFormat extends Error {}

export interface RunFile {
  id: string;
  pid: number;
  started: string;
  zone: string;
  workspace: string;
  journals: string[];
}

export interface SeatFile {
  pid: number;
  since: string;
  provider: string;
  run: string;
}

export interface Cooldown {
  provider: string;
  /** Unix seconds. */
  until: number;
  reason: string;
}

/** A provider's request ledger: the UTC day, its request count, and the requests of the last minute. */
export interface RateLedger {
  /** yyyyMMdd, UTC. */
  day: number;
  dayRequests: number;
  requests: { id: number; atMs: number; inputTokens: number }[];
}

/** The fields of a provider in providers.json the panel uses; nothing else is read, keys never. */
export interface ProviderConfig {
  name: string;
  maxConcurrent: number;
  rpm: number;
  tpm: number;
  rpd: number;
  enabled: boolean;
  reviewOnly: boolean;
}

function text(buf: Buffer): string {
  const s = buf.toString('utf8');
  return s.charCodeAt(0) === 0xfeff ? s.slice(1) : s;
}

function lines(buf: Buffer): string[] {
  return text(buf).split(/\r?\n/);
}

// A header cut short is a file being written, not an unknown format.
function checkHeader(first: string, header: string, what: string): void {
  if (first === header) return;
  if (header.startsWith(first)) throw new Error(`${what} is incomplete`);
  throw new UnsupportedFormat(`${what} header "${first.slice(0, 40)}"`);
}

function pid(s: string, what: string): number {
  const n = Number(s);
  if (!Number.isInteger(n) || n <= 0) throw new Error(`${what}: bad process id`);
  return n;
}

export function parseProjects(buf: Buffer): string[] {
  const json = JSON.parse(text(buf)) as unknown;
  if (typeof json !== 'object' || json === null) throw new Error('projects.json is not an object');
  const { version, projects } = json as { version?: unknown; projects?: unknown };
  if (version !== PROJECTS_VERSION) throw new UnsupportedFormat(`projects.json version ${String(version)}`);
  if (!Array.isArray(projects) || !projects.every((p) => typeof p === 'string')) {
    throw new Error('projects.json: projects is not a list of paths');
  }
  return projects as string[];
}

export function parseRunFile(buf: Buffer): RunFile {
  const l = lines(buf);
  checkHeader(l[0], RUN_HEADER, 'run file');
  if (l.length < 6) throw new Error('run file is incomplete');
  return {
    id: l[1],
    pid: pid(l[2], 'run file'),
    started: l[3],
    zone: l[4],
    workspace: l[5],
    journals: l.slice(6).filter((j) => j.length > 0),
  };
}

export function parseSeatFile(buf: Buffer): SeatFile {
  const l = lines(buf);
  checkHeader(l[0], SEAT_HEADER, 'seat file');
  if (l.length < 5) throw new Error('seat file is incomplete');
  return { pid: pid(l[1], 'seat file'), since: l[2], provider: l[3], run: l[4] };
}

class Cursor {
  private pos = 0;

  constructor(private readonly buf: Buffer) {}

  private need(n: number): void {
    if (this.pos + n > this.buf.length) throw new Error('health.bin is truncated');
  }

  u8(): number {
    this.need(1);
    return this.buf.readUInt8(this.pos++);
  }

  u32(): number {
    this.need(4);
    const v = this.buf.readUInt32LE(this.pos);
    this.pos += 4;
    return v;
  }

  i32(): number {
    this.need(4);
    const v = this.buf.readInt32LE(this.pos);
    this.pos += 4;
    return v;
  }

  i64(): number {
    this.need(8);
    const v = this.buf.readBigInt64LE(this.pos);
    this.pos += 8;
    return Number(v);
  }

  // .NET BinaryWriter string: 7-bit encoded byte length, then UTF-8.
  str(): string {
    let len = 0;
    for (let shift = 0; ; shift += 7) {
      if (shift > 28) throw new Error('health.bin: bad string length');
      const b = this.u8();
      len += (b & 0x7f) * 2 ** shift;
      if ((b & 0x80) === 0) break;
    }
    this.need(len);
    const s = this.buf.toString('utf8', this.pos, this.pos + len);
    this.pos += len;
    return s;
  }
}

export function parseHealth(buf: Buffer): Cooldown[] {
  if (buf.length === 0) return [];
  const c = new Cursor(buf);
  const magic = c.u32();
  if (magic !== HEALTH_MAGIC) throw new UnsupportedFormat(`health.bin magic 0x${magic.toString(16)}`);
  const version = c.u8();
  if (version !== HEALTH_VERSION) throw new UnsupportedFormat(`health.bin version ${version}`);
  const count = c.i32();
  if (count < 0) throw new Error('health.bin: bad count');
  const out: Cooldown[] = [];
  for (let i = 0; i < count; i++) {
    out.push({ provider: c.str(), until: c.i64(), reason: c.str() });
  }
  return out;
}

export function parseRate(buf: Buffer): RateLedger {
  if (buf.length === 0) return { day: 0, dayRequests: 0, requests: [] };
  const c = new Cursor(buf);
  const magic = c.u32();
  if (magic !== RATE_MAGIC) throw new UnsupportedFormat(`rate ledger magic 0x${magic.toString(16)}`);
  const version = c.u8();
  if (version !== RATE_VERSION) throw new UnsupportedFormat(`rate ledger version ${version}`);
  const day = c.i32();
  const dayRequests = c.i32();
  const count = c.i32();
  if (count < 0) throw new Error('rate ledger: bad count');
  const requests: RateLedger['requests'] = [];
  for (let i = 0; i < count; i++) requests.push({ id: c.i64(), atMs: c.i64(), inputTokens: c.i64() });
  return { day, dayRequests, requests };
}

// providers.json is configuration written by hand: property names are matched without case, as Vise reads them.
function field(o: Record<string, unknown>, name: string): unknown {
  const want = name.toLowerCase();
  for (const k of Object.keys(o)) if (k.toLowerCase() === want) return o[k];
  return undefined;
}

/**
 * JSON as Vise reads providers.json: with line and block comments and trailing commas, which are taken out here
 * outside strings before the text is parsed.
 */
export function parseJsonc(source: string): unknown {
  let out = '';
  for (let i = 0; i < source.length; i++) {
    const c = source[i];
    if (c === '"') {
      let j = i + 1;
      while (j < source.length && source[j] !== '"') j += source[j] === '\\' ? 2 : 1;
      out += source.slice(i, j + 1);
      i = j;
    } else if (c === '/' && source[i + 1] === '/') {
      while (i < source.length && source[i] !== '\n') i++;
      out += '\n';
    } else if (c === '/' && source[i + 1] === '*') {
      const end = source.indexOf('*/', i + 2);
      i = end < 0 ? source.length : end + 1;
      out += ' ';
    } else {
      out += c;
    }
  }
  return JSON.parse(withoutTrailingCommas(out));
}

// A comma followed only by blanks and a closing bracket goes; commas inside strings stay.
function withoutTrailingCommas(json: string): string {
  let out = '';
  for (let i = 0; i < json.length; i++) {
    const c = json[i];
    if (c === '"') {
      let j = i + 1;
      while (j < json.length && json[j] !== '"') j += json[j] === '\\' ? 2 : 1;
      out += json.slice(i, j + 1);
      i = j;
      continue;
    }
    if (c === ',' && /^\s*[}\]]/.test(json.slice(i + 1))) continue;
    out += c;
  }
  return out;
}

export function parseProviders(buf: Buffer): ProviderConfig[] {
  const json = parseJsonc(text(buf));
  const list = typeof json === 'object' && json !== null ? field(json as Record<string, unknown>, 'providers') : undefined;
  if (!Array.isArray(list)) throw new Error('providers.json: no providers list');
  const n = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) && v > 0 ? v : 0);
  const out: ProviderConfig[] = [];
  for (const p of list) {
    if (typeof p !== 'object' || p === null) continue;
    const o = p as Record<string, unknown>;
    const name = field(o, 'name');
    if (typeof name !== 'string') continue;
    out.push({
      name,
      maxConcurrent: n(field(o, 'maxConcurrent')),
      rpm: n(field(o, 'rpm')),
      tpm: n(field(o, 'tpm')),
      rpd: n(field(o, 'rpd')),
      enabled: field(o, 'enabled') !== false,
      reviewOnly: field(o, 'reviewOnly') === true,
    });
  }
  return out;
}

/** The file name Vise gives a provider's ledger. */
export function safeName(name: string): string {
  return name.replace(/[^\p{L}\p{N}\-_.]/gu, '_');
}
