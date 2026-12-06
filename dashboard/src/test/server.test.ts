import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, test } from 'node:test';
import { createServer } from '../server.js';
import { StateBuilder } from '../state.js';
import { type Fixture, NOW, makeFixture } from './fixture.js';

const here = path.dirname(fileURLToPath(import.meta.url));
let fx: Fixture;
let server: http.Server;
let base: string;

before(async () => {
  fx = makeFixture();
  server = createServer({
    builder: new StateBuilder({ home: fx.home, days: 2, now: () => NOW }),
    indexHtml: path.join(here, '..', '..', 'static', 'index.html'),
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
});
after(async () => {
  await new Promise((resolve) => server.close(resolve));
  fx.cleanup();
});

const run = (journal: string) => fetch(`${base}/api/run?journal=${encodeURIComponent(journal)}`);

test('/ serves the page and /api/state the state', async () => {
  const page = await fetch(`${base}/`);
  assert.equal(page.status, 200);
  assert.match(await page.text(), /<title>Vise runs<\/title>/);
  const res = await fetch(`${base}/api/state`);
  assert.equal(res.status, 200);
  const state = await res.json();
  assert.equal(state.kpis.running, 1);
  assert.equal(state.runs.length, 7);
});

test('/api/run gives the card of a journal of a known project', async () => {
  const res = await run(fx.journals.ok);
  assert.equal(res.status, 200);
  const card = await res.json();
  assert.equal(card.summary.end.status, 'ok');
  assert.equal(card.report, 'STATUS: done\nall good\n');
  assert.deepEqual(card.gates.map((g: { gate: string; passed: boolean }) => [g.gate, g.passed]), [['tests', true]]);
  assert.deepEqual(card.warnings.map((w: { text: string }) => w.text), ['slow tool']);
  assert.equal(card.events.length, 7);
  const switched = await (await run(fx.journals.switched)).json();
  assert.deepEqual(switched.switches.map((s: { from: string; to: string }) => [s.from, s.to]), [['p1', 'p2']]);
});

test('/api/run refuses paths outside the sessions of known projects', async () => {
  const outside = path.join(fx.dir, 'secret.jsonl');
  fs.writeFileSync(outside, '{}\n');
  const sessions = path.join(fx.repo, '.vise', 'sessions');
  for (const p of [
    outside,
    path.join(fx.home, 'projects.json'),
    path.join(sessions, '..', '..', '..', 'secret.jsonl'),
    path.join(sessions, 'alpha', 'missing.jsonl'),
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
