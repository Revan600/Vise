import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { pathKey } from '../paths.js';
import { type RunRow, type State, StateBuilder } from '../state.js';
import { type Fixture, NOW, makeFixture } from './fixture.js';

let fx: Fixture;
let builder: StateBuilder;
let state: State;

const row = (name: string): RunRow => {
  const r = state.runs.find((x) => pathKey(x.journal) === pathKey(fx.journals[name]));
  assert.ok(r, `row ${name}`);
  return r;
};
const close = (a: number, b: number) => assert.ok(Math.abs(a - b) < 1e-9, `${a} != ${b}`);

before(() => {
  fx = makeFixture();
  builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  state = builder.build();
});
after(() => fx.cleanup());

test('the window holds the journals of the last days and nothing else', () => {
  const names = Object.keys(fx.journals).filter((n) => state.runs.some((r) => pathKey(r.journal) === pathKey(fx.journals[n])));
  assert.deepEqual(names.sort(), ['future', 'ok', 'reviewer', 'running', 'silent', 'switched', 'yesterday']);
  assert.ok(!state.runs.some((r) => r.journal.endsWith('conversation.jsonl')));
});

test('a run listed by a live run file is running, with what it does now', () => {
  const r = row('running');
  assert.equal(r.status, 'running');
  assert.equal(r.doing, 'running read_file');
  assert.equal(r.provider, 'p1');
  assert.equal(r.servedBy, 'upstream-x');
  assert.equal(r.mode, 'implement');
  assert.equal(r.steps, 1);
  close(r.costUsd, 0.01);
  assert.deepEqual(r.tokens, { input: 100, cacheRead: 40, cacheWrite: 5, output: 10 });
  assert.equal(r.pid, process.pid);
  assert.equal(r.silentMs, 8 * 60_000);
});

test('a reviewer journal is its own row under its run', () => {
  const r = row('reviewer');
  assert.equal(r.status, 'running');
  assert.equal(r.round, 1);
  assert.equal(r.zone, 'alpha');
  assert.equal(r.mode, 'review');
  assert.equal(r.doing, 'waiting for a seat (p3)');
  assert.equal(pathKey(r.parent!), pathKey(fx.journals.running));
});

test('a run whose last event is runner_end has ended with that status', () => {
  const ok = row('ok');
  assert.equal(ok.status, 'ended');
  assert.equal(ok.endStatus, 'ok');
  assert.equal(ok.wallMs, 600_000);
  assert.equal(ok.steps, 2);
  assert.equal(ok.hasReport, true);
  assert.equal(ok.warnings, 1);
  close(ok.costUsd, 0.05);
});

test('a run without an end and without a live process is silent, and says for how long', () => {
  const r = row('silent');
  assert.equal(r.status, 'silent');
  assert.equal(r.silentMs, 80 * 60_000);
  assert.equal(r.doing, null);
});

test('the provider switched to wins, costs are split by the provider that served them, unknown events are skipped', () => {
  const r = row('switched');
  assert.equal(r.status, 'ended');
  assert.equal(r.endStatus, 'fail');
  assert.equal(r.provider, 'p2');
  assert.equal(r.servedBy, 'served-by-z');
  assert.equal(r.switches, 1);
  close(r.costUsd, 0.03);
  const by = Object.fromEntries(state.costByProvider.map((p) => [p.provider, p.costUsd]));
  close(by.p1, 0.07);
  close(by.p2, 1.12);
  close(by.p3, 0.005);
  assert.equal(by.p9, undefined);
});

test('a journal of an unknown schema is shown as unsupported and adds no cost', () => {
  const r = row('future');
  assert.equal(r.status, 'unsupported');
  assert.equal(r.costUsd, 0);
});

test('header figures: running now, ended today ok / not ok, cost today and over the window', () => {
  assert.equal(state.kpis.running, 1);
  assert.equal(state.kpis.endedTodayOk, 1);
  assert.equal(state.kpis.endedTodayNotOk, 1);
  close(state.kpis.costToday, 0.195);
  close(state.kpis.costWindow, 1.195);
});

test('seats of live holders, unknown seat formats, cooling providers and run files', () => {
  assert.deepEqual(
    state.seats.map((s) => [s.provider, s.seat, s.pid, s.unsupported !== null]),
    [['p1', 0, process.pid, false], ['p5-0.holder', 0, null, true]],
  );
  assert.deepEqual(state.cooling.map((c) => [c.provider, c.reason]), [['p2', 'rate limit']]);
  assert.equal(state.liveRuns.filter((r) => r.unsupported).length, 1);
  assert.equal(state.liveRuns.filter((r) => r.alive).length, 1);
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

test('days narrows the window', () => {
  const narrow = new StateBuilder({ home: fx.home, days: 1, now: () => NOW }).build();
  assert.ok(!narrow.runs.some((r) => pathKey(r.journal) === pathKey(fx.journals.yesterday)));
  close(narrow.kpis.costWindow, 0.195);
});
