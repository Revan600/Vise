#!/usr/bin/env node
'use strict';

const { spawnSync } = require('node:child_process');
const path = require('node:path');

const TARGETS = {
  'win32:x64': { pkg: '@revan600/vise-win32-x64', bin: 'bin/vise.exe' },
  'linux:x64': { pkg: '@revan600/vise-linux-x64', bin: 'bin/vise' },
  'darwin:arm64': { pkg: '@revan600/vise-darwin-arm64', bin: 'bin/vise' },
};

const key = `${process.platform}:${process.arch}`;
const target = TARGETS[key];
if (!target) {
  console.error(`vise-cli: unsupported platform ${key}. Supported: ${Object.keys(TARGETS).join(', ')}.`);
  console.error('Build from source: https://github.com/Revan600/Vise/blob/main/docs/building.md');
  process.exit(1);
}

let binary;
try {
  const pkgDir = path.dirname(require.resolve(`${target.pkg}/package.json`));
  binary = path.join(pkgDir, target.bin);
} catch {
  console.error(`vise-cli: missing optional platform package '${target.pkg}'.`);
  console.error('Reinstall without --no-optional, or download a binary from https://github.com/Revan600/Vise/releases');
  process.exit(1);
}

const result = spawnSync(binary, process.argv.slice(2), { stdio: 'inherit' });
if (result.error) {
  console.error(`vise-cli: failed to launch ${binary}: ${result.error.message}`);
  process.exit(1);
}

if (result.signal) {
  process.kill(process.pid, result.signal);
}

process.exit(result.status ?? 1);
