import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { pathKey } from '../paths.js';
import { type RunRow, type State, StateBuilder } from '../state.js';
import { type Fixture, NOW, close, makeFixture } from './fixture.js';

let fx: Fixture;
let builder: StateBuilder;
let state: State;

const row = (name: string, s: State = state): RunRow => {
  const r = s.runs.find((x) => pathKey(x.journal) === pathKey(fx.journals[name]));
  assert.ok(r, `row ${name}`);
  return r;
};

before(() => {
  fx = makeFixture();
  builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  state = builder.build();
});
after(() => fx.cleanup());

test('the window holds the journals of the last days and nothing else', () => {
  const names = Object.keys(fx.journals).filter((n) => state.runs.some((r) => pathKey(r.journal) === pathKey(fx.journals[n])));
  // The bench's A/B cells are runs of the project too.
  assert.deepEqual(names.sort(), ['ab:t1-a-1', 'ab:t1-b-1', 'ab:t1-b-2', 'future', 'ok', 'okReviewer', 'reviewer', 'running', 'silent', 'switched', 'yesterday']);
  assert.ok(!state.runs.some((r) => r.journal.endsWith('conversation.jsonl')));
});

test('a run listed by a live run file is running, with what it does now and the seat it holds', () => {
  const r = row('running');
  assert.equal(r.status, 'running');
  assert.equal(r.doing, 'running read_file');
  assert.equal(r.provider, 'p1');
  assert.equal(r.servedBy, 'upstream-x');
  assert.deepEqual(r.seat, { n: 1, of: 2 });
  assert.equal(r.waitingSeat, false);
  assert.equal(r.steps, 2);
  close(r.costUsd, 0.03);
  assert.deepEqual(r.tokens, { input: 150, cacheRead: 80, cacheWrite: 10, output: 20 });
  assert.equal(r.pid, process.pid);
  assert.equal(r.silentMs, 8 * 60_000);
  assert.equal(r.sessionZone, 'alpha');
});

test('the sparkline carries prompt tokens by step with trims and switches marked', () => {
  assert.deepEqual(row('running').spark, { steps: 2, max: 145, points: [145, 95], trims: [2], switches: [] });
  assert.deepEqual(row('switched').spark.switches, [2]);
  assert.deepEqual(row('ok').spark.trims, []);
});

test('a reviewer journal is its own row under its run, its zone as its session names it', () => {
  const r = row('reviewer');
  assert.equal(r.status, 'running');
  assert.equal(r.round, 1);
  assert.equal(r.zone, 'alpha/review');
  assert.equal(r.mode, 'review');
  assert.equal(r.doing, 'waiting for a seat (p3)');
  assert.equal(r.waitingSeat, true);
  assert.equal(pathKey(r.parent!), pathKey(fx.journals.running));
  assert.equal(pathKey(row('okReviewer').parent!), pathKey(fx.journals.ok), 'an ended reviewer goes to the run before it');
});

test('a run whose last event is runner_end has ended with that status', () => {
  const ok = row('ok');
  assert.equal(ok.status, 'ended');
  assert.equal(ok.endStatus, 'ok');
  assert.equal(ok.wallMs, 600_000);
  assert.equal(ok.steps, 2);
  assert.equal(ok.hasReport, true);
  assert.equal(ok.warnings, 1);
  assert.equal(ok.seat, null);
  close(ok.costUsd, 0.05);
});

test('a run without an end and without a live process is silent, and says for how long', () => {
  const r = row('silent');
  assert.equal(r.status, 'silent');
  assert.equal(r.silentMs, 80 * 60_000);
  assert.equal(r.doing, null);
});

test('the provider switched to wins and unknown events are skipped', () => {
  const r = row('switched');
  assert.equal(r.status, 'ended');
  assert.equal(r.endStatus, 'fail');
  assert.equal(r.provider, 'p2');
  assert.equal(r.servedBy, 'served-by-z');
  assert.equal(r.switches, 1);
  close(r.costUsd, 0.03);
});

test('a journal of an unknown schema is shown as unsupported and adds no cost', () => {
  const r = row('future');
  assert.equal(r.status, 'unsupported');
  assert.equal(r.costUsd, 0);
});

test('header figures: running, waiting for a seat, ended today, cost today and over the window, cache hit', () => {
  assert.equal(state.kpis.running, 1);
  assert.equal(state.kpis.waitingSeat, 0, 'a reviewer waiting is not a run waiting');
  // The A/B cells add two ok, one failed and one silent run, $10.1 and 7 responses.
  assert.equal(state.kpis.endedTodayOk, 3);
  assert.equal(state.kpis.endedTodayNotOk, 2);
  close(state.kpis.costToday, 10.319);
  close(state.kpis.costWindow, 11.319);
  // 17 responses: cache read 680 over input 1650 + cache read 680 + cache write 85.
  close(state.kpis.cacheHit!, 680 / 2415);
});

test('projects: runs, outcomes, cost and the last run in the window', () => {
  assert.equal(state.projectRows.length, 1);
  const p = state.projectRows[0];
  assert.equal(p.runs, 10);
  assert.equal(p.running, 1);
  assert.equal(p.ok, 4);
  assert.equal(p.notOk, 5, 'fail, silent and unsupported, and the A/B cells failed and silent');
  close(p.costUsd, 11.319);
  assert.equal(p.lastRun, row('running').start);
});

test('a project filter keeps that project; an unknown project shows all', () => {
  const one = builder.build({ project: fx.repo });
  assert.equal(one.project, fx.repo.replace(/\\/g, '/'));
  assert.equal(one.runs.length, state.runs.length);
  const other = builder.build({ project: path.join(fx.dir, 'elsewhere') });
  assert.equal(other.project, null);
});

test('seats of live holders, unknown seat formats and cooling providers', () => {
  assert.deepEqual(
    state.seats.map((s) => [s.provider, s.seat, s.pid, s.unsupported !== null]),
    [['p1', 0, process.pid, false], ['p5-0.holder', 0, null, true]],
  );
  assert.deepEqual(state.cooling.map((c) => [c.provider, c.reason]), [['p2', 'rate limit']]);
});

test('a home file that cannot be read keeps its previous value', () => {
  const health = path.join(fx.home, 'health.bin');
  const saved = fs.readFileSync(health);
  fs.rmSync(health);
  fs.mkdirSync(health);
  try {
    const again = builder.build();
    assert.deepEqual(again.cooling.map((c) => c.provider), ['p2']);
  } finally {
    fs.rmdirSync(health);
    fs.writeFileSync(health, saved);
  }
});

test('the window narrows and widens without reading journals again', () => {
  const read = builder.tracker.bytesRead;
  const narrow = builder.build({ days: 1 });
  assert.ok(!narrow.runs.some((r) => pathKey(r.journal) === pathKey(fx.journals.yesterday)));
  close(narrow.kpis.costWindow, 10.319);
  builder.build({ days: 2 });
  assert.equal(builder.tracker.bytesRead, read, 'summaries of the longer window stay in memory');
  const wide = builder.build({ days: 7 });
  assert.ok(wide.runs.some((r) => pathKey(r.journal) === pathKey(fx.journals.old)));
  assert.ok(builder.tracker.bytesRead > read, 'a journal new to the window is read');
});
