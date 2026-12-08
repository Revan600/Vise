import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { pathKey } from '../paths.js';
import { type RunRow, StateBuilder } from '../state.js';
import { type Fixture, NOW, ev, lines, makeFixture, minutesAgo } from './fixture.js';

let fx: Fixture;
let builder: StateBuilder;

before(async () => {
  fx = makeFixture();
  builder = new StateBuilder({ home: fx.home, days: 2, now: () => NOW });
  await builder.build();
});
after(() => fx.cleanup());

const row = async (name: string): Promise<RunRow> =>
  (await builder.build()).runs.find((r) => pathKey(r.journal) === pathKey(fx.journals[name]))!;

test('a journal that ended and that no live run lists is not read again; one a live run lists is', async () => {
  fs.appendFileSync(fx.journals.ok, lines([ev.warning(minutesAgo(1), 'late')]));
  const read = builder.tracker.bytesRead;
  assert.equal((await row('ok')).status, 'ended');
  assert.equal(builder.tracker.bytesRead, read, 'no writer: not looked at');

  const runs = path.join(fx.home, 'runs');
  fs.writeFileSync(path.join(runs, 'again.run'), ['vise-run 1', 'a-1', String(process.pid), minutesAgo(1).toISOString(), 'beta', fx.repo, fx.journals.ok].join('\n') + '\n');
  fs.writeFileSync(path.join(runs, 'again.lock'), '');
  assert.equal((await row('ok')).status, 'running', 'a live run writes it: read');
  assert.ok(builder.tracker.bytesRead > read);
});

test('a missing report is looked for again only while a live run writes the journal', async () => {
  const report = (name: string) => fs.writeFileSync(fx.journals[name].replace(/\.jsonl$/, '.md'), 'STATUS: done\n');
  assert.equal((await row('switched')).hasReport, false);
  report('switched');
  assert.equal((await row('switched')).hasReport, false, 'its run is gone: the answer stays');

  const runs = path.join(fx.home, 'runs');
  fs.writeFileSync(path.join(runs, 'ending.run'), ['vise-run 1', 'e-1', String(process.pid), minutesAgo(1).toISOString(), 'eps', fx.repo, fx.journals.yesterday].join('\n') + '\n');
  fs.writeFileSync(path.join(runs, 'ending.lock'), '');
  assert.equal((await row('yesterday')).hasReport, false);
  report('yesterday');
  assert.equal((await row('yesterday')).hasReport, true, 'written after runner_end while the run lives: found');
});
