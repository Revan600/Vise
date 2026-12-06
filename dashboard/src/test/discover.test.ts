import assert from 'node:assert/strict';
import path from 'node:path';
import test from 'node:test';
import { journalRef, ownRoots, ownerOf } from '../discover.js';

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
