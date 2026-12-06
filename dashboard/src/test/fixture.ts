import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/** The fixed "now" of the fixture: local noon, so "today" never crosses midnight. */
export const NOW = new Date(2026, 11, 6, 12, 0, 0);

export const close = (a: number, b: number): void => assert.ok(Math.abs(a - b) < 1e-9, `${a} != ${b}`);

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

/** A rate ledger byte by byte: magic, version, day, day's requests, count, then (id, at ms, input tokens). */
export function rateBin(day: number, dayRequests: number, requests: { atMs: number; tokens: number }[], magic = 0x54415256, version = 1): Buffer {
  const buf = Buffer.alloc(17 + requests.length * 24);
  buf.writeUInt32LE(magic, 0);
  buf.writeUInt8(version, 4);
  buf.writeInt32LE(day, 5);
  buf.writeInt32LE(dayRequests, 9);
  buf.writeInt32LE(requests.length, 13);
  requests.forEach((r, i) => {
    const at = 17 + i * 24;
    buf.writeBigInt64LE(BigInt(r.atMs * 1000 + i), at);
    buf.writeBigInt64LE(BigInt(r.atMs), at + 8);
    buf.writeBigInt64LE(BigInt(r.tokens), at + 16);
  });
  return buf;
}

export function utcDay(d: Date): number {
  return d.getUTCFullYear() * 10_000 + (d.getUTCMonth() + 1) * 100 + d.getUTCDate();
}

type Ev = Record<string, unknown>;

export const ev = {
  session: (at: Date, provider: string, mode = 'implement', schema = 1, zone = 'z'): Ev =>
    ({ type: 'session', ts: at.toISOString(), schema, zone, mode, provider, model: `${provider}-model` }),
  response: (at: Date, step: number, costUsd: number, servedBy?: string, input = 100): Ev => ({
    type: 'response', ts: at.toISOString(), step, inputTokens: input, cacheReadTokens: 40, cacheWriteTokens: 5,
    outputTokens: 10, reasoningTokens: 0, costUsd, ...(servedBy ? { servedBy } : {}), modelMs: 900,
  }),
  toolCall: (at: Date, step: number, tool: string, input = '{"path":"a.cs"}'): Ev => ({ type: 'tool_call', ts: at.toISOString(), step, tool, input }),
  seat: (at: Date, provider: string, seat: number): Ev => ({ type: 'seat', ts: at.toISOString(), provider, seat, waitedMs: 0 }),
  seatWait: (at: Date, provider: string): Ev => ({ type: 'seat_wait', ts: at.toISOString(), provider, seats: 1, waitedMs: 60000 }),
  note: (at: Date, text: string): Ev => ({ type: 'note', ts: at.toISOString(), text }),
  trim: (at: Date, step: number, freedTokens: number): Ev =>
    ({ type: 'context_trim', ts: at.toISOString(), step, results: 3, promptTokens: 90_000, freedTokens }),
  warning: (at: Date, text: string): Ev => ({ type: 'warning', ts: at.toISOString(), text }),
  final: (at: Date, text: string): Ev => ({ type: 'final', ts: at.toISOString(), text }),
  gate: (at: Date, gate: string, passed: boolean, feedback = ''): Ev => ({ type: 'gate', ts: at.toISOString(), gate, passed, feedback }),
  end: (at: Date, status: string, wallMs: number, costUsd: number): Ev => ({ type: 'runner_end', ts: at.toISOString(), status, wallMs, costUsd }),
  switch: (at: Date, step: number, from: string, to: string): Ev =>
    ({ type: 'provider_switch', ts: at.toISOString(), step, from, to, model: `${to}-model`, reason: 'rate limited' }),
  unknown: (at: Date): Ev => ({ type: 'from_the_future', ts: at.toISOString(), costUsd: 99 }),
};

export const lines = (events: Ev[]): string => events.map((e) => JSON.stringify(e) + '\n').join('');

export const DIFF = 'diff --git a/a.cs b/a.cs\n--- a/a.cs\n+++ b/a.cs\n@@ -1,2 +1,2 @@\n-old line\n+new line\n context\n';

export interface Fixture {
  dir: string;
  home: string;
  repo: string;
  journals: Record<string, string>;
  cleanup(): void;
}

function writeJournal(dir: string, start: Date, events: Ev[]): string {
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, `${stamp(start)}.jsonl`);
  fs.writeFileSync(file, lines(events));
  return file;
}

/**
 * A Vise home and one project with: a running run with a seat, a trim, a diff and a reviewer (this process is the live
 * run), a run ended ok with a report, a silent run (its run file names a dead process), a run that switched providers
 * and failed, a run of yesterday, a run older than the window, a journal of an unknown schema, a conversation file;
 * providers.json, a rate ledger, a review bench with two labels and an A/B label.
 */
export function makeFixture(): Fixture {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-dashboard-'));
  const home = path.join(dir, 'home');
  const repo = path.join(dir, 'repo');
  const sessions = path.join(repo, '.vise', 'sessions');
  const journals: Record<string, string> = {};
  const write = (name: string, zone: string, start: Date, events: Ev[], sub = ''): string =>
    (journals[name] = writeJournal(path.join(sessions, zone, sub), start, events));

  let t = minutesAgo(10);
  write('running', 'alpha', t, [
    ev.session(t, 'p1', 'implement', 1, 'alpha'), ev.seat(t, 'p1', 0), ev.note(t, 'preloaded 2 target(s) the brief names'),
    ev.response(minutesAgo(9), 1, 0.01, 'upstream-x'), ev.toolCall(minutesAgo(9), 1, 'edit'), ev.toolCall(minutesAgo(8.8), 1, 'run_tests', '{}'),
    ev.trim(minutesAgo(8.6), 2, 500), ev.response(minutesAgo(8.5), 2, 0.02, 'upstream-x', 50), ev.toolCall(minutesAgo(8), 2, 'read_file'),
  ]);
  fs.writeFileSync(path.join(sessions, 'alpha', 'conversation.jsonl'), lines([ev.session(t, 'p9'), ev.response(t, 1, 50)]));
  fs.writeFileSync(path.join(sessions, 'alpha', 'changes.diff'), DIFF);
  t = minutesAgo(2);
  write('reviewer', 'alpha', t, [ev.session(t, 'p3', 'review', 1, 'alpha/review'), ev.response(minutesAgo(1.5), 1, 0.005), ev.seatWait(minutesAgo(1), 'p3')], path.join('review', 'round-1'));

  t = minutesAgo(60);
  const ok = write('ok', 'beta', t, [
    ev.session(t, 'p1', 'implement', 1, 'beta'), ev.response(minutesAgo(55), 1, 0.02), ev.warning(minutesAgo(54), 'slow tool'),
    ev.response(minutesAgo(52), 2, 0.03), ev.final(minutesAgo(51), 'done'), ev.gate(minutesAgo(50.5), 'tests', true, 'all green'),
    ev.end(minutesAgo(50), 'ok', 600_000, 0.05),
  ]);
  fs.writeFileSync(ok.replace(/\.jsonl$/, '.md'), 'STATUS: done\nall good\n');
  t = minutesAgo(52);
  write('okReviewer', 'beta', t, [
    ev.session(t, 'p3', 'review', 1, 'beta/review'), ev.response(minutesAgo(51.8), 1, 0.004), ev.final(minutesAgo(51.7), 'REVIEW: green\nnothing'),
    ev.gate(minutesAgo(51.6), 'form', true), ev.end(minutesAgo(51.5), 'ok', 20_000, 0.004),
  ], path.join('review', 'round-1'));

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

  // The bench: entries, two review labels and an A/B label.
  const vise = path.join(repo, '.vise');
  fs.mkdirSync(path.join(vise, 'bench'), { recursive: true });
  fs.writeFileSync(path.join(vise, 'bench', 'entries.json'), JSON.stringify({
    entries: [
      { name: 'e-found', base: 'b1', work: 'w1', must: [{ class: 'b', what: 'null input', pattern: 'null check' }] },
      { name: 'e-missed', base: 'b2', work: 'w2', must: [{ class: 'b', what: 'loop bound', pattern: 'off[- ]by[- ]one' }] },
      { name: 'e-norev', base: 'b3', work: 'w3', must: [{ class: 'b', what: 'anything', pattern: '.' }] },
      { name: 'e-clean', base: 'b4', work: 'w4', must: [], clean: true, falseAlarm: 'race' },
    ],
  }));
  const label = (name: string, files: Record<string, string>) => {
    const d = path.join(vise, 'cache', 'bench', name);
    fs.mkdirSync(d, { recursive: true });
    for (const [f, text] of Object.entries(files)) fs.writeFileSync(path.join(d, f), text);
  };
  const cost = (usd: number) => `REVIEW COST: wall 30 s, steps 4, tools 6, tokens in/cache/out 1000/500/100, USD ${usd.toFixed(4)}\n`;
  label('l1', {
    'out-e-found-pa.txt': 'REVIEW: findings  provider pa, findings 2, pack 3 item(s)\n'
      + '  FINDING 1 (class b) Foo.cs:10 - missing NULL CHECK on the input\n  FINDING 2 (class c) Bar.cs:3 - naming\n' + cost(0.12),
    'out-e-missed-pa.txt': 'REVIEW: findings  provider pa, findings 1, pack 1 item(s)\r\n  FINDING 1 (class b) Baz.cs:7 - something else\r\n' + cost(0.05),
    'out-e-norev-pa.txt': 'REVIEW: error - the provider failed  provider pa, findings 0, pack 0 item(s)\n',
    'out-e-clean-pa.txt': 'REVIEW: findings  provider pa, findings 1, pack 1 item(s)\n  FINDING 1 (class b) X.cs:1 - a possible race on the counter\n' + cost(0.01),
    'notes.txt': 'not an output\n',
  });
  label('l2', { 'out-e-found-pa.txt': 'REVIEW: green  provider pa, findings 0, pack 1 item(s)\n' + cost(0.02) });
  const ab = path.join(vise, 'cache', 'bench', 'ab1', 'ab');
  fs.mkdirSync(ab, { recursive: true });
  fs.writeFileSync(path.join(ab, 'ab-cells.tsv'), 't1-a-1\ta\tt1\r\nt1-b-1\tb\tt1\r\nt1-b-2\tb\tt1\r\nt1-a-2\ta\tt1\r\n');
  const cell = (zone: string, start: Date, events: Ev[]) => {
    const file = writeJournal(path.join(ab, zone, '.vise', 'sessions', zone), start, events);
    journals[`ab:${zone}`] = file;
  };
  t = minutesAgo(300);
  cell('t1-a-1', t, [ev.session(t, 'p1'), ev.response(t, 1, 0.1), ev.response(t, 2, 0.2), ev.end(t, 'ok', 1000, 0.3)]);
  cell('t1-b-1', t, [ev.session(t, 'p2'), ev.response(t, 1, 0.5), ev.end(t, 'fail', 1000, 0.5)]);
  cell('t1-b-2', minutesAgo(400), [ev.session(t, 'p2'), ev.response(t, 1, 9)]);
  cell('t1-b-2', t, [ev.session(t, 'p2'), ev.response(t, 1, 0.1), ev.response(t, 2, 0.1), ev.response(t, 3, 0.1), ev.end(t, 'ok', 1000, 0.3)]);
  // t1-a-2 has no journal yet: left out, as the bench leaves it out.

  fs.mkdirSync(path.join(home, 'runs'), { recursive: true });
  fs.mkdirSync(path.join(home, 'seats'), { recursive: true });
  fs.mkdirSync(path.join(home, 'rate'), { recursive: true });
  fs.writeFileSync(path.join(home, 'projects.json'), JSON.stringify({ version: 1, projects: [repo.replace(/\\/g, '/')] }, null, 2));
  fs.writeFileSync(path.join(home, 'providers.json'), JSON.stringify({
    providers: [
      { name: 'p1', api: 'openai', url: 'http://x', model: 'm', keyFile: 'SECRET-KEY-FILE', maxConcurrent: 2, rpm: 10, tpm: 100000, rpd: 1000 },
      { name: 'p2', api: 'openai', url: 'http://x', model: 'm', keyEnv: 'SECRET_ENV', enabled: false },
      { name: 'p3', api: 'anthropic', url: 'http://x', model: 'm', reviewOnly: true, maxConcurrent: 1 },
    ],
  }));
  const runFile = (pid: number, zone: string, js: string[]): string =>
    ['vise-run 1', `${pid}-abc`, String(pid), minutesAgo(10).toISOString(), zone, repo, ...js].join('\n') + '\n';
  // The running run's conversation: the task, a reasoning step with a call, a long result, the model's text.
  fs.writeFileSync(journals.running.replace(/\.jsonl$/, '.transcript.jsonl'), [
    { role: 'user', content: [{ type: 'text', text: 'Fix the bound.' }] },
    { role: 'assistant', content: [{ type: 'thinking', text: 'look first', data: { signature: 'x' } }, { type: 'tool_use', id: 'c1', name: 'read_file', input: { path: 'a.cs' } }] },
    { role: 'user', content: [{ type: 'tool_result', id: 'c1', content: 'y'.repeat(9000), error: false }] },
    { role: 'assistant', content: [{ type: 'text', text: 'Reading done.' }] },
  ].map((m) => JSON.stringify(m)).join('\n') + '\n');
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
  const nowMs = NOW.getTime();
  fs.writeFileSync(path.join(home, 'rate', 'p1.bin'), rateBin(utcDay(NOW), 42, [
    { atMs: nowMs - 120_000, tokens: 9999 },
    { atMs: nowMs - 50_000, tokens: 1000 },
    { atMs: nowMs - 20_000, tokens: 2000 },
    { atMs: nowMs - 1_000, tokens: 3000 },
  ]));
  fs.writeFileSync(path.join(home, 'rate', 'p3.bin'), rateBin(utcDay(NOW), 1, [], 0x54415256, 2));

  return { dir, home, repo, journals, cleanup: () => fs.rmSync(dir, { recursive: true, force: true }) };
}
