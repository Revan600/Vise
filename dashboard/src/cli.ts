#!/usr/bin/env node
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import { defaultHome } from './home.js';
import { createServer } from './server.js';
import { StateBuilder } from './state.js';

const USAGE = `vise-dashboard - a read-only web panel for the runs of every vise process on this machine

Usage: vise-dashboard [--port <n>] [--home <dir>] [--days <n>]

  --port  port on 127.0.0.1 (default 8787)
  --home  the Vise home (default: VISE_HOME, else ~/.vise)
  --days  how many days of runs to show (default 2)
`;

function positive(value: string | undefined, fallback: number, name: string, integer: boolean): number {
  if (value === undefined) return fallback;
  const n = Number(value);
  if (!Number.isFinite(n) || n <= 0 || (integer && !Number.isInteger(n))) {
    process.stderr.write(`vise-dashboard: --${name} must be a positive ${integer ? 'integer' : 'number'}\n`);
    process.exit(2);
  }
  return n;
}

function main(): void {
  let values;
  try {
    ({ values } = parseArgs({
      options: {
        port: { type: 'string' },
        home: { type: 'string' },
        days: { type: 'string' },
        help: { type: 'boolean', short: 'h' },
      },
    }));
  } catch (e) {
    process.stderr.write(`vise-dashboard: ${e instanceof Error ? e.message : String(e)}\n\n${USAGE}`);
    process.exit(2);
  }
  if (values.help) {
    process.stdout.write(USAGE);
    return;
  }
  const port = positive(values.port, 8787, 'port', true);
  const days = positive(values.days, 2, 'days', false);
  const home = path.resolve(values.home ?? defaultHome());
  const here = path.dirname(fileURLToPath(import.meta.url));
  const server = createServer({
    builder: new StateBuilder({ home, days }),
    indexHtml: path.join(here, '..', 'static', 'index.html'),
  });
  server.on('error', (e) => {
    process.stderr.write(`vise-dashboard: ${e.message}\n`);
    process.exit(1);
  });
  server.listen(port, '127.0.0.1', () => {
    process.stdout.write(`vise-dashboard: http://127.0.0.1:${port}/  (home ${home}, last ${days} days)\n`);
  });
}

main();
