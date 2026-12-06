import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import { parseProviders, parseRate, UnsupportedFormat } from '../contract.js';
import { type ProviderRow, buildProviders } from '../providers.js';
import { StateBuilder } from '../state.js';
import { type Fixture, NOW, close, makeFixture, rateBin } from './fixture.js';

let fx: Fixture;
let rows: ProviderRow[];
const p = (name: string): ProviderRow => {
  const r = rows.find((x) => x.name === name);
  assert.ok(r, name);
  return r;
};

before(() => {
  fx = makeFixture();
  const builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  rows = buildProviders(builder.collect(), builder.isAlive);
});
after(() => fx.cleanup());

test('the rate ledger reads byte by byte; an unknown magic or version is unsupported', () => {
  const l = parseRate(rateBin(20261206, 7, [{ atMs: 1_000, tokens: 5 }, { atMs: 2_000, tokens: 6 }]));
  assert.equal(l.day, 20261206);
  assert.equal(l.dayRequests, 7);
  assert.deepEqual(l.requests.map((r) => [r.atMs, r.inputTokens]), [[1000, 5], [2000, 6]]);
  assert.throws(() => parseRate(rateBin(1, 1, [], 0x11111111)), UnsupportedFormat);
  assert.throws(() => parseRate(rateBin(1, 1, [], undefined, 2)), UnsupportedFormat);
  const cut = rateBin(1, 1, [{ atMs: 1, tokens: 1 }]);
  assert.throws(() => parseRate(cut.subarray(0, cut.length - 3)), (e) => !(e instanceof UnsupportedFormat));
});

test('providers.json gives only the limit fields; keys are never read out', () => {
  const parsed = parseProviders(Buffer.from('{"Providers":[{"Name":"x","MaxConcurrent":3,"apiKey":"k","keyFile":"f","enabled":false}]}'));
  assert.deepEqual(parsed, [{ name: 'x', maxConcurrent: 3, rpm: 0, tpm: 0, rpd: 0, enabled: false, reviewOnly: false }]);
  assert.ok(!JSON.stringify(rows).includes('SECRET'));
});

test('seats taken of max, last-minute rpm and tpm, today against rpd', () => {
  const p1 = p('p1');
  assert.equal(p1.configured, true);
  assert.equal(p1.seatsTaken, 1);
  assert.equal(p1.maxConcurrent, 2);
  assert.deepEqual(p1.rpm, { used: 3, limit: 10 }, 'the request two minutes old is out of the minute');
  assert.deepEqual(p1.tpm, { used: 6000, limit: 100000 });
  assert.deepEqual(p1.rpd, { used: 42, limit: 1000 });
  assert.equal(p1.cooling, null);
});

test('cooling, disabled and review-only providers; an unknown ledger format is said', () => {
  const p2 = p('p2');
  assert.equal(p2.enabled, false);
  assert.equal(p2.cooling?.reason, 'rate limit');
  assert.equal(p2.rpm, null, 'no limits and no ledger');
  const p3 = p('p3');
  assert.equal(p3.reviewOnly, true);
  assert.match(p3.rateUnsupported ?? '', /version 2/);
});

test('runs, steps, cost and cache hit over the window by the provider that served each step', () => {
  assert.deepEqual([p('p1').runs, p('p1').steps], [4, 7]);
  close(p('p1').costUsd, 0.39);
  assert.deepEqual([p('p2').runs, p('p2').steps], [6, 8]);
  close(p('p2').costUsd, 10.92);
  assert.deepEqual([p('p3').runs, p('p3').steps], [2, 2]);
  close(p('p3').costUsd, 0.009);
  // p1 served 7 steps (2 of an A/B cell): input 6 x 100 + 50, cache read 7 x 40, cache write 7 x 5.
  close(p('p1').cacheHit!, 280 / (650 + 280 + 35));
  assert.equal(rows.some((r) => r.name === 'p9'), false, 'a conversation file is not a journal');
});
