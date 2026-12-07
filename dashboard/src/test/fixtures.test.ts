import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { parseHealth, parseProjects, parseRunFile } from '../contract.js';
import { JournalTracker } from '../journal.js';

// Written by Vise's own writers (tests/Vise.Integration.Tests/ContractFixtureTests.cs): what the panel reads for real.
const fixtures = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'tests', 'fixtures', 'contract');
const read = (name: string): Buffer => fs.readFileSync(path.join(fixtures, name));
const at = (iso: string): number => Date.parse(iso) / 1000;

test('health.bin as Vise writes it', () => {
  assert.deepEqual(parseHealth(read('health.bin')), [
    { provider: 'p1', until: at('2026-12-06T11:00:00Z'), reason: 'HTTP 502 bad gateway' },
    { provider: 'pü', until: at('2026-12-07T10:00:00Z'), reason: 'account: no balance' },
  ]);
});

test('projects.json as Vise writes it', () => {
  assert.deepEqual(parseProjects(read('projects.json')), ['C:/work/shop', '/home/dev/api']);
});

test('a run file as Vise writes it', () => {
  const run = parseRunFile(read(path.join('runs', 'r1.run')));
  assert.equal(run.id, 'r1');
  assert.equal(run.pid, 4242);
  assert.equal(run.zone, 'pricing');
  assert.equal(run.workspace, 'C:/work/shop');
  assert.deepEqual(run.journals, ['C:/work/shop/.vise/sessions/pricing/20261206-100000.jsonl']);
  assert.equal(Date.parse(run.started), Date.parse('2026-12-06T10:00:00Z'));
});

test('a journal as Vise writes it', () => {
  const s = new JournalTracker().read(path.join(fixtures, 'journal.jsonl'))!;
  assert.equal(s.steps, 2);
  assert.ok(Math.abs(s.costUsd - 0.015) < 1e-9, 'the compaction is paid for');
  assert.equal(s.provider, 'p2');
  assert.equal(s.switches, 1);
  assert.equal(s.end?.status, 'ok');
  assert.equal(s.seat, null, 'the seat was given back before the gates');
  assert.deepEqual(s.tokens, { input: 1500, cacheRead: 800, cacheWrite: 10, output: 70 });
  assert.deepEqual(s.compactions, [{ step: 3, before: 120_000, after: 30_000 }]);
});
