// Parsers of the files in the Vise home, as src/Vise.Contracts/Host/HostFiles.cs describes them.

export const RUN_HEADER = 'vise-run 1';
export const SEAT_HEADER = 'vise-seat 1';
export const HEALTH_MAGIC = 0x544c4856;
export const HEALTH_VERSION = 1;
export const PROJECTS_VERSION = 1;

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
