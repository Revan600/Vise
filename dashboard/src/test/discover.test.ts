import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { discover, journalRef, ownRoots, ownerOf } from '../discover.js';

const root = path.resolve('/work/shop');
const clone = path.join(root, '.vise', 'cache', 'reviews', 'pushed');

test('a workspace in a project cache belongs to that project and is not a project of its own', () => {
  assert.equal(ownerOf(clone), root);
  assert.equal(ownerOf(root), root);
  assert.deepEqual(ownRoots(['C:/work/shop', 'C:/work/shop/.vise/cache/reviews/pushed', 'C:/work/other']), ['C:/work/shop', 'C:/work/other']);
});

test('a reviewer journal in the clone of a branch review is a run of the project that owns it', () => {
  const ref = journalRef(path.join(clone, '.vise', 'sessions', 'pushed', 'review', 'round-1', '20261206-031000.jsonl'))!;
  assert.equal(ref.project, root);
  assert.equal(ref.zone, 'pushed');
  assert.equal(ref.round, 1);
});

test('journals of workspaces in the project cache are found, a few folders down, as the project runs', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-discover-'));
  try {
    const project = path.join(dir, 'shop');
    const journal = (workspace: string, zone: string) => {
      const sessions = path.join(workspace, '.vise', 'sessions', zone);
      fs.mkdirSync(sessions, { recursive: true });
      fs.writeFileSync(path.join(sessions, '20261206-050000.jsonl'), '{}\n');
    };
    journal(project, 'own');
    journal(path.join(project, '.vise', 'cache', 'reviews', 'pushed'), 'pushed');
    journal(path.join(project, '.vise', 'cache', 'a', 'b', 'c', 'deep'), 'deep');
    journal(path.join(project, '.vise', 'cache', 'a', 'b', 'c', 'd', 'too-deep'), 'lost');
    // The snapshot store is not searched: a workspace never lives there.
    journal(path.join(project, '.vise', 'cache', 'objects', 'ab'), 'store');
    journal(path.join(project, '.vise', 'cache', 'a', 'objects'), 'nested');
    const found = await discover(project, new Date(2000, 0, 1));
    assert.deepEqual(found.map((r) => r.zone).sort(), ['deep', 'nested', 'own', 'pushed']);
    assert.ok(found.every((r) => r.project === project));
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
