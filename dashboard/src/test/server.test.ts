import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, test } from 'node:test';
import { createServer } from '../server.js';
import { StateBuilder } from '../state.js';
import { DIFF, type Fixture, NOW, makeFixture } from './fixture.js';

const here = path.dirname(fileURLToPath(import.meta.url));
let fx: Fixture;
let server: http.Server;
let base: string;
let collects = 0;

before(async () => {
  fx = makeFixture();
  const builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  const collect = builder.collect.bind(builder);
  builder.collect = (view) => {
    collects++;
    return collect(view);
  };
  server = createServer({ builder, indexHtml: path.join(here, '..', '..', 'static', 'index.html') });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
});
after(async () => {
  await new Promise((resolve) => server.close(resolve));
  fx.cleanup();
});

const get = (p: string) => fetch(base + p);
const run = (journal: string) => get(`/api/run?journal=${encodeURIComponent(journal)}`);

test('/ serves the page; /api/state takes the window and the project', async () => {
  const page = await get('/');
  assert.equal(page.status, 200);
  assert.match(await page.text(), /<title>Vise runs<\/title>/);
  const state = await (await get('/api/state')).json();
  assert.equal(state.kpis.running, 1);
  assert.equal(state.runs.length, 8);
  const day = await (await get('/api/state?days=1')).json();
  assert.equal(day.days, 1);
  assert.equal(day.runs.length, 7);
  assert.equal((await get('/api/state?days=0')).status, 400);
});

test('/api/providers answers for the open section', async () => {
  const providers = await (await get('/api/providers')).json();
  assert.deepEqual(providers.map((p: { name: string }) => p.name), ['p1', 'p2', 'p3']);
  assert.equal((await get('/api/bench')).status, 404);
});

test('the state and the providers of one view share one reading of the journals', async () => {
  const before = collects;
  assert.equal((await get('/api/state?days=3')).status, 200);
  assert.equal((await get('/api/providers?days=3')).status, 200);
  assert.equal(collects - before, 1, 'the same view');
  assert.equal((await get('/api/providers?days=4')).status, 200);
  assert.equal(collects - before, 2, 'another view reads on its own');
});

test('the card of a running run: timeline, diff, reviewer rounds and the transcript', async () => {
  const res = await run(fx.journals.running);
  assert.equal(res.status, 200);
  const card = await res.json();
  assert.equal(card.status, 'running');
  assert.equal(card.stopCommand, undefined, 'the panel offers no way to stop a run');
  assert.deepEqual(card.transcript.messages.map((m: { role: string }) => m.role), ['user', 'assistant', 'user', 'assistant']);
  assert.deepEqual(card.transcript.messages[1].blocks.map((b: { type: string; name?: string }) => b.name ?? b.type), ['thinking', 'read_file']);
  const result = card.transcript.messages[2].blocks[0];
  assert.deepEqual([result.type, result.text.length, result.chars], ['tool_result', 8000, 9000]);
  assert.deepEqual(card.timeline.map((e: { kind: string }) => e.kind), ['start', 'note', 'first edit', 'tests', 'trim']);
  assert.deepEqual(card.trims.map((t: { step: number; freedTokens: number }) => [t.step, t.freedTokens]), [[2, 500]]);
  assert.equal(card.diff.text, DIFF);
  assert.equal(card.diff.truncated, false);
  assert.deepEqual(card.reviews.map((r: { round: number; status: string | null }) => [r.round, r.status]), [[1, null]]);
  assert.equal(card.toolCalls, undefined, 'the transcript shows the calls');
  assert.deepEqual(card.costBySteps, [0.01, 0.02]);
  assert.equal(card.report, null);
});

test('the card of ended runs: gates, review round, report, provider path; no transcript from an older Vise', async () => {
  const ok = await (await run(fx.journals.ok)).json();
  assert.equal(ok.status, 'ok');
  assert.equal(ok.transcript, null);
  assert.equal(ok.report, 'STATUS: done\nall good\n');
  assert.deepEqual(ok.gates.map((g: { gate: string; passed: boolean }) => [g.gate, g.passed]), [['tests', true]]);
  assert.deepEqual(ok.reviews.map((r: { status: string; verdict: string; gatesPassed: number }) => [r.status, r.verdict, r.gatesPassed]), [['ok', 'REVIEW: green', 1]]);
  assert.equal(ok.diff, null);
  const switched = await (await run(fx.journals.switched)).json();
  assert.equal(switched.providerPath, 'p1 -> p2 at step 2');
  assert.deepEqual(switched.switches.map((s: { from: string; to: string }) => [s.from, s.to]), [['p1', 'p2']]);
  const silent = await (await run(fx.journals.silent)).json();
  assert.equal(silent.status, 'silent');
});

test('a journal in a workspace Vise made in the project cache opens; other files of the cache do not', async () => {
  const cache = path.join(fx.repo, '.vise', 'cache');
  const sessions = path.join(cache, 'bench', 'l1', 'work', 'e-p', '.vise', 'sessions', 'e');
  fs.mkdirSync(sessions, { recursive: true });
  const journal = path.join(sessions, '20261206-050000.jsonl');
  fs.writeFileSync(journal, JSON.stringify({ type: 'session', ts: NOW.toISOString(), schema: 1, zone: 'e', mode: 'review', provider: 'p1', model: 'm' }) + '\n');
  const index = path.join(cache, 'index', 'code.jsonl');
  fs.mkdirSync(path.dirname(index), { recursive: true });
  fs.writeFileSync(index, '{}\n');

  assert.equal((await run(journal)).status, 200);
  assert.equal((await run(index)).status, 403);
  assert.equal((await run(path.join(cache, 'bench', 'l1', 'work', 'e-p', '.vise', 'sessions'))).status, 403);
});

test('/api/run refuses paths outside the sessions and review clones of known projects', async () => {
  const outside = path.join(fx.dir, 'secret.jsonl');
  fs.writeFileSync(outside, '{}\n');
  const vise = path.join(fx.repo, '.vise');
  for (const p of [
    outside,
    path.join(fx.home, 'projects.json'),
    path.join(vise, 'sessions', '..', '..', '..', 'secret.jsonl'),
    path.join(vise, 'sessions', 'alpha', 'missing.jsonl'),
    path.join(vise, 'sessions', 'alpha', 'changes.diff'),
    path.join(vise, 'vise.json'),
    'secret.jsonl',
    '',
  ]) {
    assert.equal((await run(p)).status, 403, p);
  }
});

test('a request with a foreign host name is refused', async () => {
  const port = (server.address() as AddressInfo).port;
  const status = await new Promise<number>((resolve, reject) => {
    http
      .get({ host: '127.0.0.1', port, path: '/api/state', headers: { host: 'evil.example:80' } }, (res) => {
        res.resume();
        resolve(res.statusCode ?? 0);
      })
      .on('error', reject);
  });
  assert.equal(status, 403);
});
