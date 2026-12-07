import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { JournalTracker } from '../journal.js';
import { readCard, readTranscript } from '../runcard.js';
import { NOW, ev, lines } from './fixture.js';

// As Vise writes it (src/Vise.Contracts/Events/RunEvent.cs, ContextCompacted).
const compact = (at: Date, step: number) => ({
  type: 'context_compact', ts: at.toISOString(), step, promptTokens: 120_000, tokensAfter: 30_000, tailTurns: 2, notesWords: 1800,
  notesFrom: 'text', attempts: 1, outputTokens: 4000, costUsd: 0.004, notes: '## Plan\n1. done', state: 'STATE (computed by the harness from your calls) after step 3',
});

function withRun(check: (journal: string) => void): void {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-compact-'));
  try {
    const journal = path.join(dir, '20261206-120000.jsonl');
    fs.writeFileSync(journal, lines([ev.session(NOW, 'p1'), ev.response(NOW, 1, 0.01), ev.response(NOW, 2, 0.02), compact(NOW, 3), ev.response(NOW, 3, 0.01)]));
    // The transcript: two steps, the boundary, the compacted first message, the last turn again, then the step after.
    fs.writeFileSync(journal.replace(/\.jsonl$/, '.transcript.jsonl'), [
      { role: 'user', content: [{ type: 'text', text: 'task' }] },
      { role: 'assistant', content: [{ type: 'text', text: 'a1' }] },
      { role: 'user', content: [{ type: 'text', text: 'r1' }] },
      { role: 'assistant', content: [{ type: 'text', text: 'a2' }] },
      { role: 'user', content: [{ type: 'text', text: 'r2' }] },
      { compaction: { tail: 2 } },
      { role: 'user', content: [{ type: 'text', text: 'task' }, { type: 'text', text: '[context compacted] at step 3' }] },
      { role: 'assistant', content: [{ type: 'text', text: 'a2' }] },
      { role: 'user', content: [{ type: 'text', text: 'r2' }] },
      { role: 'assistant', content: [{ type: 'text', text: 'a3' }] },
    ].map((m) => JSON.stringify(m)).join('\n') + '\n');
    check(journal);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

test('a compaction counts its cost in the run and lists where it ran and what it left', () => {
  withRun((journal) => {
    const s = new JournalTracker().read(journal)!;
    assert.equal(s.steps, 3, 'the notes request is no step');
    assert.equal(s.costUsd.toFixed(3), '0.044');
    assert.deepEqual(s.compactions, [{ step: 3, before: 120_000, after: 30_000 }]);
  });
});

test('the card shows a compaction in the timeline and with its notes and state', () => {
  withRun((journal) => {
    const card = readCard(journal, false, (f) => f);
    assert.ok(card.timeline.some((e) => e.kind === 'compact' && e.step === 3));
    assert.deepEqual(card.compactions.map((c) => [c.step, c.tailTurns, c.notes]), [[3, 2, '## Plan\n1. done']]);
  });
});

test('the transcript marks a compaction and does not show the kept turns twice', () => {
  withRun((journal) => {
    const t = readTranscript(journal.replace(/\.jsonl$/, '.transcript.jsonl'))!;
    const said = t.messages.map((m) => (m.role === 'compaction' ? 'compaction' : m.blocks.map((b) => b.text).join('+')));
    assert.deepEqual(said, ['task', 'a1', 'r1', 'a2', 'r2', 'compaction', 'task+[context compacted] at step 3', 'a3']);
  });
});
