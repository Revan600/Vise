import assert from 'node:assert/strict';
import fs from 'node:fs';
import { after, before, test } from 'node:test';
import { type BenchEntry, BenchReader, type ProjectBench, scoreOutput } from '../bench.js';
import { type Fixture, close, makeFixture } from './fixture.js';

let fx: Fixture;
let bench: ProjectBench;

before(() => {
  fx = makeFixture();
  const all = new BenchReader().read([fx.repo]);
  assert.equal(all.length, 1);
  bench = all[0];
});
after(() => fx.cleanup());

const entry: BenchEntry = { name: 'e', must: [{ class: 'b', what: 'w', pattern: 'null check' }], clean: false, falseAlarm: null };

test('a hit is the case-blind pattern over the finding line after "(class x) "', () => {
  const found = scoreOutput('REVIEW: findings\n  FINDING 1 (class b) A.cs:1 - Null Check missing\n', 'e', 'p', entry);
  assert.equal(found.kind, 'found');
  assert.equal(found.extras, 0);
  const inClass = scoreOutput('REVIEW: findings\n  FINDING 1 (class b) A.cs:1 - other\nnull check outside a finding\n', 'e', 'p', entry);
  assert.equal(inClass.kind, 'missed', 'text outside a finding line is not a hit');
  assert.equal(inClass.extras, 1);
  const open = scoreOutput('REVIEW: findings\n  OPEN FINDING 2 (class a) B.cs - a null check\n', 'e', 'p', entry);
  assert.equal(open.kind, 'found', 'an OPEN FINDING counts');
});

test('REVIEW: error or no REVIEW line is not scored', () => {
  assert.equal(scoreOutput('REVIEW: error - timeout\n  FINDING 1 (class b) x - null check\n', 'e', 'p', entry).kind, 'no-review');
  assert.equal(scoreOutput('  FINDING 1 (class b) x - null check\n', 'e', 'p', entry).kind, 'no-review');
  assert.equal(scoreOutput('﻿REVIEW: findings\n  FINDING 1 (class b) x - null check\n', 'e', 'p', entry).kind, 'no-review',
    'a byte order mark stays a character, as for the bench');
  assert.equal(scoreOutput('REVIEW: error - timeout\n', 'e', 'p', entry).why, 'timeout');
});

test('label totals as ReviewScore counts them', () => {
  const l1 = bench.labels.find((l) => l.label === 'l1')!;
  assert.equal(l1.totals.length, 1);
  const t = l1.totals[0];
  assert.equal(t.provider, 'pa');
  assert.equal(t.reviewed, 3);
  assert.equal(t.noReview, 1);
  assert.deepEqual([t.found, t.total], [1, 2]);
  assert.deepEqual([t.flagged, t.clean], [1, 1]);
  assert.equal(t.extras, 2, 'the naming finding and the one that matched no must-find');
  close(t.costUsd, 0.18);
  const hit = l1.outputs.find((o) => o.entry === 'e-found')!.hits[0].hit;
  assert.match(hit ?? '', /NULL CHECK/);
});

test('the matrix: entry by label, found / missed / no review / flagged / no output', () => {
  assert.deepEqual(bench.entries, ['e-found', 'e-missed', 'e-norev', 'e-clean']);
  assert.deepEqual(bench.matrix.columns, ['l1', 'l2']);
  assert.deepEqual(
    bench.matrix.rows.map((r) => [r.entry, ...r.cells.map((c) => c?.kind ?? null)]),
    [
      ['e-found', 'found', 'missed'],
      ['e-missed', 'missed', 'no-output'],
      ['e-norev', 'no-review', 'no-output'],
      ['e-clean', 'flagged', 'no-output'],
    ],
  );
});

test('an A/B label: per-arm runs, ok, mean steps, cost and model minutes from the latest journal of each cell', () => {
  const ab = bench.labels.find((l) => l.label === 'ab1')!.ab!;
  assert.deepEqual(ab.runs.map((r) => [r.zone, r.arm, r.status, r.steps]), [
    ['t1-a-1', 'a', 'ok', 2],
    ['t1-b-1', 'b', 'fail', 1],
    ['t1-b-2', 'b', 'ok', 3],
  ]);
  const [a, b] = ab.arms;
  assert.deepEqual([a.arm, a.runs, a.ok, a.meanSteps], ['a', 1, 1, 2]);
  close(a.meanCostUsd, 0.3);
  close(a.meanModelMin, (2 * 900) / 60_000);
  assert.deepEqual([b.arm, b.runs, b.ok, b.meanSteps], ['b', 2, 1, 2]);
  close(b.meanCostUsd, 0.4);
});

test('without entries.json, outputs are counted, not scored', () => {
  const reader = new BenchReader();
  const entries = `${fx.repo}/.vise/bench/entries.json`;
  const saved = fs.readFileSync(entries);
  fs.rmSync(entries);
  try {
    const b = reader.read([fx.repo])[0];
    assert.equal(b.entries, null);
    const t = b.labels.find((l) => l.label === 'l1')!.totals[0];
    assert.deepEqual([t.reviewed, t.noReview, t.total, t.extras], [3, 1, 0, 4]);
  } finally {
    fs.writeFileSync(entries, saved);
  }
});
