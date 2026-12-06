import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { parseJsonc, parseProviders } from '../contract.js';
import { applyEvent, newSummary, parseEvent } from '../journal.js';
import { allowedJournal } from '../runcard.js';
import { localHost } from '../server.js';
import { type RunRow, projectRows, runAlive } from '../state.js';
import { NOW, ev } from './fixture.js';

test('a provider named like a property of every object is counted like any other', () => {
  const s = newSummary();
  applyEvent(s, parseEvent(JSON.stringify(ev.session(NOW, 'constructor')))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.response(NOW, 1, 0.5)))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.session(NOW, '__proto__')))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.response(NOW, 2, 0.25)))!);

  assert.equal(s.byProvider['constructor'].steps, 1);
  assert.equal(s.byProvider['__proto__'].costUsd, 0.25);
  assert.equal(({} as Record<string, unknown>)['costUsd'], undefined);
});

test('providers.json is read with comments and trailing commas, as Vise reads it', () => {
  const text = `{
    // the pool
    "providers": [
      { "name": "a//b", "url": "http://x/*not a comment*/", "maxConcurrent": 2, }, /* last one */
    ],
  }`;

  assert.deepEqual(parseProviders(Buffer.from(text)).map((p) => [p.name, p.maxConcurrent]), [['a//b', 2]]);
  assert.deepEqual(parseJsonc('{"s": "a, ]"}'), { s: 'a, ]' });
});

test('only a local host name with at most a port is local', () => {
  const local = (host: string): boolean => localHost({ headers: { host } });

  for (const ok of ['127.0.0.1', '127.0.0.1:8787', 'localhost:8787', '[::1]:8787', 'LOCALHOST']) assert.ok(local(ok), ok);
  for (const bad of ['[::1]evil.com', '127.0.0.1:8787@evil.com', 'evil.com', '127.0.0.1.evil.com', 'localhost:80:81', '']) assert.ok(!local(bad), bad);
});

test('a folder named like a journal is no journal', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-allowed-'));
  try {
    const sessions = path.join(root, '.vise', 'sessions', 'z');
    fs.mkdirSync(path.join(sessions, 'folder.jsonl'), { recursive: true });
    fs.writeFileSync(path.join(sessions, 'run.jsonl'), '');

    assert.equal(allowedJournal(path.join(sessions, 'folder.jsonl'), [root]), null);
    assert.ok(allowedJournal(path.join(sessions, 'run.jsonl'), [root]));
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('a run whose lock is gone is over, even when its process id lives again', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-runs-'));
  try {
    const run = path.join(dir, 'a.run');
    fs.writeFileSync(run, '');

    assert.equal(runAlive(run, 1, () => true), false);
    fs.writeFileSync(path.join(dir, 'a.lock'), '');
    assert.equal(runAlive(run, 1, () => true), true);
    assert.equal(runAlive(run, 1, () => false), false);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('a review standing alone counts as a run of its project; one under a run does not', () => {
  const base = { project: 'C:/p', costUsd: 1, status: 'ended', endStatus: 'ok', start: NOW.toISOString() };
  const rows = [
    { ...base, journal: 'a', round: null, parent: null },
    { ...base, journal: 'b', round: 1, parent: 'a' },
    { ...base, journal: 'c', round: 1, parent: null },
  ] as unknown as RunRow[];

  const [p] = projectRows(['C:/p'], rows);

  assert.equal(p.runs, 2);
  assert.equal(p.costUsd, 3);
});
