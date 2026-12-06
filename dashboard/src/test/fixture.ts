import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/** The fixed "now" of the fixture: local noon, so "today" never crosses midnight. */
export const NOW = new Date(2026, 11, 6, 12, 0, 0);

export const minutesAgo = (m: number): Date => new Date(NOW.getTime() - m * 60_000);

/** A process id that is no longer alive. */
export function deadPid(): number {
  const r = spawnSync(process.execPath, ['-e', '']);
  return r.pid!;
}

export function stamp(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`;
}

/** .NET BinaryWriter string: 7-bit encoded byte length, then UTF-8. */
export function dotnetString(s: string): Buffer {
  const bytes = Buffer.from(s, 'utf8');
  const len: number[] = [];
  let n = bytes.length;
  do {
    let b = n & 0x7f;
    n >>>= 7;
    if (n > 0) b |= 0x80;
    len.push(b);
  } while (n > 0);
  return Buffer.concat([Buffer.from(len), bytes]);
}

export function healthBin(entries: { provider: string; until: number; reason: string }[], magic = 0x544c4856, version = 1): Buffer {
  const head = Buffer.alloc(9);
  head.writeUInt32LE(magic, 0);
  head.writeUInt8(version, 4);
  head.writeInt32LE(entries.length, 5);
  const parts: Buffer[] = [head];
  for (const e of entries) {
    parts.push(dotnetString(e.provider));
    const until = Buffer.alloc(8);
    until.writeBigInt64LE(BigInt(e.until));
    parts.push(until, dotnetString(e.reason));
  }
  return Buffer.concat(parts);
}

type Ev = Record<string, unknown>;

export const ev = {
  session: (at: Date, provider: string, mode = 'implement', schema = 1, zone = 'z'): Ev =>
    ({ type: 'session', ts: at.toISOString(), schema, zone, mode, provider, model: `${provider}-model` }),
  response: (at: Date, step: number, costUsd: number, servedBy?: string): Ev => ({
    type: 'response', ts: at.toISOString(), step, inputTokens: 100, cacheReadTokens: 40, cacheWriteTokens: 5,
    outputTokens: 10, reasoningTokens: 0, costUsd, ...(servedBy ? { servedBy } : {}), modelMs: 900,
  }),
  toolCall: (at: Date, step: number, tool: string): Ev => ({ type: 'tool_call', ts: at.toISOString(), step, tool, input: '{"path":"a.cs"}' }),
  seatWait: (at: Date, provider: string): Ev => ({ type: 'seat_wait', ts: at.toISOString(), provider, seats: 1, waitedMs: 60000 }),
  warning: (at: Date, text: string): Ev => ({ type: 'warning', ts: at.toISOString(), text }),
  final: (at: Date, text: string): Ev => ({ type: 'final', ts: at.toISOString(), text }),
  gate: (at: Date, gate: string, passed: boolean, feedback = ''): Ev => ({ type: 'gate', ts: at.toISOString(), gate, passed, feedback }),
  end: (at: Date, status: string, wallMs: number, costUsd: number): Ev => ({ type: 'runner_end', ts: at.toISOString(), status, wallMs, costUsd }),
  switch: (at: Date, step: number, from: string, to: string): Ev =>
    ({ type: 'provider_switch', ts: at.toISOString(), step, from, to, model: `${to}-model`, reason: 'rate limited' }),
  unknown: (at: Date): Ev => ({ type: 'from_the_future', ts: at.toISOString(), costUsd: 99 }),
};

export const lines = (events: Ev[]): string => events.map((e) => JSON.stringify(e) + '\n').join('');

export interface Fixture {
  dir: string;
  home: string;
  repo: string;
  journals: Record<string, string>;
  cleanup(): void;
}

/**
 * A Vise home and one project with: a running run with a reviewer (this process is the live run), a run ended ok
 * with a report, a silent run (its run file names a dead process), a run that switched providers and failed, a run
 * of yesterday, a run older than the window, a journal of an unknown schema and a conversation file.
 */
export function makeFixture(): Fixture {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-dashboard-'));
  const home = path.join(dir, 'home');
  const repo = path.join(dir, 'repo');
  const sessions = path.join(repo, '.vise', 'sessions');
  const journals: Record<string, string> = {};
  const write = (name: string, zone: string, start: Date, events: Ev[], sub = ''): string => {
    const d = path.join(sessions, zone, sub);
    fs.mkdirSync(d, { recursive: true });
    const file = path.join(d, `${stamp(start)}.jsonl`);
    fs.writeFileSync(file, lines(events));
    journals[name] = file;
    return file;
  };

  let t = minutesAgo(10);
  write('running', 'alpha', t, [ev.session(t, 'p1', 'implement', 1, 'alpha'), ev.response(minutesAgo(9), 1, 0.01, 'upstream-x'), ev.toolCall(minutesAgo(8), 1, 'read_file')]);
  fs.writeFileSync(path.join(sessions, 'alpha', 'conversation.jsonl'), lines([ev.session(t, 'p9'), ev.response(t, 1, 50)]));
  t = minutesAgo(2);
  write('reviewer', 'alpha', t, [ev.session(t, 'p3', 'review', 1, 'alpha'), ev.response(minutesAgo(1.5), 1, 0.005), ev.seatWait(minutesAgo(1), 'p3')], path.join('review', 'round-1'));

  t = minutesAgo(60);
  const ok = write('ok', 'beta', t, [
    ev.session(t, 'p1', 'implement', 1, 'beta'), ev.response(minutesAgo(55), 1, 0.02), ev.warning(minutesAgo(54), 'slow tool'),
    ev.response(minutesAgo(52), 2, 0.03), ev.final(minutesAgo(51), 'done'), ev.gate(minutesAgo(50.5), 'tests', true, 'all green'),
    ev.end(minutesAgo(50), 'ok', 600_000, 0.05),
  ]);
  fs.writeFileSync(ok.replace(/\.jsonl$/, '.md'), 'STATUS: done\nall good\n');

  t = minutesAgo(90);
  write('silent', 'gamma', t, [ev.session(t, 'p2', 'implement', 1, 'gamma'), ev.response(minutesAgo(89), 1, 0.1), ev.toolCall(minutesAgo(80), 1, 'run_tests')]);

  t = minutesAgo(120);
  write('switched', 'delta', t, [
    ev.session(t, 'p1', 'implement', 1, 'delta'), ev.response(minutesAgo(119), 1, 0.01), ev.switch(minutesAgo(118), 2, 'p1', 'p2'),
    ev.unknown(minutesAgo(117.5)), ev.response(minutesAgo(117), 2, 0.02, 'served-by-z'), ev.end(minutesAgo(116), 'fail', 240_000, 0.03),
  ]);

  t = minutesAgo(26 * 60);
  write('yesterday', 'eps', t, [ev.session(t, 'p2', 'implement', 1, 'eps'), ev.response(minutesAgo(26 * 60 - 1), 1, 1.0), ev.end(minutesAgo(26 * 60 - 2), 'ok', 120_000, 1.0)]);

  t = minutesAgo(5 * 24 * 60);
  write('old', 'zeta', t, [ev.session(t, 'p1'), ev.response(t, 1, 7)]);

  t = minutesAgo(30);
  write('future', 'eta', t, [ev.session(t, 'p1', 'implement', 2, 'eta'), ev.response(minutesAgo(29), 1, 3)]);

  fs.mkdirSync(path.join(home, 'runs'), { recursive: true });
  fs.mkdirSync(path.join(home, 'seats'), { recursive: true });
  fs.writeFileSync(path.join(home, 'projects.json'), JSON.stringify({ version: 1, projects: [repo.replace(/\\/g, '/')] }, null, 2));
  const runFile = (pid: number, zone: string, js: string[]): string =>
    ['vise-run 1', `${pid}-abc`, String(pid), minutesAgo(10).toISOString(), zone, repo, ...js].join('\n') + '\n';
  fs.writeFileSync(path.join(home, 'runs', 'live.run'), runFile(process.pid, 'alpha', [journals.running, journals.reviewer]));
  fs.writeFileSync(path.join(home, 'runs', 'dead.run'), runFile(deadPid(), 'gamma', [journals.silent]));
  fs.writeFileSync(path.join(home, 'runs', 'newer.run'), 'vise-run 9\nx\n');
  const seat = (pid: number, provider: string) => `vise-seat 1\n${pid}\n${minutesAgo(9).toISOString()}\n${provider}\n${process.pid}-abc\n`;
  fs.writeFileSync(path.join(home, 'seats', 'p1-0.holder'), seat(process.pid, 'p1'));
  fs.writeFileSync(path.join(home, 'seats', 'p2-1.holder'), seat(deadPid(), 'p2'));
  fs.writeFileSync(path.join(home, 'seats', 'p5-0.holder'), 'vise-seat 2\n1\n');
  const nowSec = Math.floor(NOW.getTime() / 1000);
  fs.writeFileSync(path.join(home, 'health.bin'), healthBin([
    { provider: 'p2', until: nowSec + 600, reason: 'rate limit' },
    { provider: 'p4', until: nowSec - 60, reason: 'expired' },
  ]));

  return { dir, home, repo, journals, cleanup: () => fs.rmSync(dir, { recursive: true, force: true }) };
}
