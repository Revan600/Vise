import assert from 'node:assert/strict';
import path from 'node:path';
import test from 'node:test';
import { journalRef, ownRoots, ownerOf } from '../discover.js';

const root = path.resolve('/work/shop');
const clone = path.join(root, '.vise', 'cache', 'bench', 'l1', 'work', 'e1-p');

test('a workspace in a project cache belongs to that project and is not a project of its own', () => {
  assert.equal(ownerOf(clone), root);
  assert.equal(ownerOf(root), root);
  assert.deepEqual(ownRoots(['C:/work/shop', 'C:/work/shop/.vise/cache/bench/l1/work/e1-p', 'C:/work/other']), ['C:/work/shop', 'C:/work/other']);
});

test('a reviewer journal in a bench clone is a run of the project that owns the bench', () => {
  const ref = journalRef(path.join(clone, '.vise', 'sessions', 'bench', 'review', 'round-1', '20261206-031000.jsonl'))!;
  assert.equal(ref.project, root);
  assert.equal(ref.zone, 'bench');
  assert.equal(ref.round, 1);
  assert.deepEqual(ref.bench, { label: 'l1', name: 'e1-p' });
});
