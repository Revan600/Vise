import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { JournalTracker } from '../journal.js';
import { NOW, ev, lines } from './fixture.js';

test('journal reading is incremental: only appended bytes are read, a partial line waits for its newline', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-journal-'));
  try {
    const file = path.join(dir, '20261206-120000.jsonl');
    const first = lines([ev.session(NOW, 'p1'), ev.response(NOW, 1, 0.5)]);
    fs.writeFileSync(file, first);
    const tracker = new JournalTracker();
    assert.equal(tracker.read(file)!.steps, 1);
    assert.equal(tracker.bytesRead, Buffer.byteLength(first));

    assert.equal(tracker.read(file)!.steps, 1);
    assert.equal(tracker.bytesRead, Buffer.byteLength(first), 'an unchanged journal is not read again');

    const second = JSON.stringify(ev.response(NOW, 2, 0.25));
    fs.appendFileSync(file, second.slice(0, 20));
    assert.equal(tracker.read(file)!.steps, 1, 'a partial line is not applied');
    fs.appendFileSync(file, second.slice(20) + '\n');
    const s = tracker.read(file)!;
    assert.equal(s.steps, 2);
    assert.equal(s.costUsd, 0.75);
    assert.equal(tracker.bytesRead, Buffer.byteLength(first) + Buffer.byteLength(second) + 1);

    const shorter = lines([ev.session(NOW, 'p2')]);
    fs.writeFileSync(file, shorter);
    const reset = tracker.read(file)!;
    assert.equal(reset.steps, 0, 'a journal written anew is read from its start');
    assert.equal(reset.provider, 'p2');
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('ended only while runner_end is the last event', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-journal-'));
  try {
    const file = path.join(dir, '20261206-120000.jsonl');
    fs.writeFileSync(file, lines([ev.session(NOW, 'p1'), ev.end(NOW, 'ok', 1, 0)]));
    const tracker = new JournalTracker();
    assert.equal(tracker.read(file)!.end?.status, 'ok');
    fs.appendFileSync(file, lines([ev.unknown(NOW)]));
    assert.equal(tracker.read(file)!.end?.status, 'ok', 'an unknown event type is skipped');
    fs.appendFileSync(file, lines([ev.warning(NOW, 'late')]));
    assert.equal(tracker.read(file)!.end, null);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
