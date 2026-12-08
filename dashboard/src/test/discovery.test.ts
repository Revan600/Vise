import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { pathKey } from '../paths.js';
import { StateBuilder } from '../state.js';
import { type Fixture, NOW, deadPid, ev, lines, makeFixture, minutesAgo, stamp } from './fixture.js';

let fx: Fixture;
let builder: StateBuilder;

before(async () => {
  fx = makeFixture();
  builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  await builder.build();
});
after(() => fx.cleanup());

const shown = async (journal: string): Promise<boolean> =>
  (await builder.build()).runs.some((r) => pathKey(r.journal) === pathKey(journal));

function journal(zone: string): string {
  const t = minutesAgo(3);
  const dir = path.join(fx.repo, '.vise', 'sessions', zone);
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, `${stamp(t)}.jsonl`);
  fs.writeFileSync(file, lines([ev.session(t, 'p1', 'implement', 1, zone), ev.end(minutesAgo(2), 'ok', 60_000, 0)]));
  return file;
}

test('the projects are walked again only when the run files or the projects change', async () => {
  const quiet = journal('quiet');
  assert.ok(!(await shown(quiet)), 'the same run files and projects: no walk');

  const runs = path.join(fx.home, 'runs');
  fs.writeFileSync(path.join(runs, 'another.run'), ['vise-run 1', 'x-1', String(deadPid()), minutesAgo(1).toISOString(), 'z', fx.repo].join('\n') + '\n');
  assert.ok(await shown(quiet), 'a run file came: walked');

  const after = journal('after');
  assert.ok(!(await shown(after)));
  fs.rmSync(path.join(runs, 'another.run'));
  assert.ok(await shown(after), 'a run file went: walked');

  const later = journal('later');
  assert.ok(!(await shown(later)));
  const projects = path.join(fx.home, 'projects.json');
  const list = JSON.parse(fs.readFileSync(projects, 'utf8'));
  list.projects.push(path.join(fx.dir, 'other').replace(/\\/g, '/'));
  fs.writeFileSync(projects, JSON.stringify(list));
  assert.ok(await shown(later), 'the projects changed: walked');
});
