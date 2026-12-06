import assert from 'node:assert/strict';
import { test } from 'node:test';
import { UnsupportedFormat, parseHealth, parseProjects, parseRunFile, parseSeatFile } from '../contract.js';
import { healthBin } from './fixture.js';

test('health.bin reads .NET BinaryWriter strings, long ones included', () => {
  const reason = 'r'.repeat(300);
  const parsed = parseHealth(healthBin([{ provider: 'p1', until: 1_800_000_000, reason }, { provider: 'zz', until: 5, reason: 'ü' }]));
  assert.deepEqual(parsed, [
    { provider: 'p1', until: 1_800_000_000, reason },
    { provider: 'zz', until: 5, reason: 'ü' },
  ]);
});

test('health.bin of an unknown magic or version is unsupported; a cut one is an error', () => {
  assert.throws(() => parseHealth(healthBin([], 0x12345678)), UnsupportedFormat);
  assert.throws(() => parseHealth(healthBin([], undefined, 2)), UnsupportedFormat);
  const full = healthBin([{ provider: 'p1', until: 1, reason: 'x' }]);
  assert.throws(() => parseHealth(full.subarray(0, full.length - 1)), (e) => !(e instanceof UnsupportedFormat));
  assert.deepEqual(parseHealth(Buffer.alloc(0)), []);
});

test('run and seat files: known header parsed, unknown header unsupported, cut header incomplete', () => {
  const run = parseRunFile(Buffer.from('vise-run 1\r\nid1\r\n42\r\n2026-12-06T10:00:00.0000000+00:00\r\nz\r\nC:\\w\r\nC:\\w\\a.jsonl\r\n'));
  assert.equal(run.pid, 42);
  assert.deepEqual(run.journals, ['C:\\w\\a.jsonl']);
  assert.throws(() => parseRunFile(Buffer.from('vise-run 2\nid\n1\nx\nz\nw\n')), UnsupportedFormat);
  assert.throws(() => parseRunFile(Buffer.from('vise-r')), (e) => !(e instanceof UnsupportedFormat));
  const seat = parseSeatFile(Buffer.from('vise-seat 1\n7\n2026-12-06T10:00:00Z\np1\nrun-1\n'));
  assert.deepEqual(seat, { pid: 7, since: '2026-12-06T10:00:00Z', provider: 'p1', run: 'run-1' });
  assert.throws(() => parseSeatFile(Buffer.from('other\n')), UnsupportedFormat);
});

test('projects.json of another version is unsupported', () => {
  assert.deepEqual(parseProjects(Buffer.from('{"version":1,"projects":["C:/x/repo"]}')), ['C:/x/repo']);
  assert.throws(() => parseProjects(Buffer.from('{"version":2,"projects":[]}')), UnsupportedFormat);
});
