import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { probeHealth } from '../daemon.js';

const cli = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'cli.js');

function runCli(args: string[]): { status: number; stdout: string; stderr: string } {
  const res = spawnSync(process.execPath, [cli, ...args], { encoding: 'utf8', timeout: 15_000 });
  return { status: res.status ?? 1, stdout: res.stdout ?? '', stderr: res.stderr ?? '' };
}

test('daemon controller starts, reports status, restarts, and stops cleanly', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'vise-dash-daemon-'));
  const home = path.join(root, 'home');
  const stateDir = path.join(root, 'state');
  fs.mkdirSync(home, { recursive: true });
  const base = ['--home', home, '--state-dir', stateDir, '--json'];

  try {
    const initial = runCli(['status', ...base]);
    assert.equal(initial.status, 1);
    assert.equal(JSON.parse(initial.stdout).running, false);

    const started = runCli(['start', '--port', '0', ...base]);
    assert.equal(started.status, 0, started.stderr || started.stdout);
    const s1 = JSON.parse(started.stdout);
    assert.equal(s1.running, true);
    assert.equal(s1.action, 'started');
    assert.ok(s1.pid > 0 && s1.port > 0);
    assert.equal(fs.readdirSync(home).length, 0, 'daemon must never write into Vise home');

    const health = await probeHealth(s1.port);
    assert.equal(health?.ok, true);
    assert.equal(health?.pid, s1.pid);

    const again = runCli(['start', '--port', '0', ...base]);
    assert.equal(again.status, 0);
    const s2 = JSON.parse(again.stdout);
    assert.equal(s2.action, 'already_running');
    assert.equal(s2.pid, s1.pid);

    const check = runCli(['status', ...base]);
    assert.equal(check.status, 0);
    assert.equal(JSON.parse(check.stdout).pid, s1.pid);

    const restarted = runCli(['restart', '--port', '0', ...base]);
    assert.equal(restarted.status, 0, restarted.stderr || restarted.stdout);
    const s3 = JSON.parse(restarted.stdout);
    assert.equal(s3.running, true);
    assert.equal(s3.action, 'started');
    assert.notEqual(s3.pid, s1.pid);

    const stopped = runCli(['stop', ...base]);
    assert.equal(stopped.status, 0);
    assert.equal(JSON.parse(stopped.stdout).action, 'stopped');

    const after = runCli(['status', ...base]);
    assert.equal(after.status, 1);
    assert.equal(JSON.parse(after.stdout).running, false);

    const stopAgain = runCli(['stop', ...base]);
    assert.equal(stopAgain.status, 0);
    assert.equal(JSON.parse(stopAgain.stdout).action, 'not_running');
  } finally {
    runCli(['stop', ...base]);
    fs.rmSync(root, { recursive: true, force: true });
  }
});
