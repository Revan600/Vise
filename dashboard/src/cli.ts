#!/usr/bin/env node
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import { type DaemonStatus, getStatus, removeRecord, startDaemon, stopDaemon, writeRecord } from './daemon.js';
import { defaultHome } from './home.js';
import { createServer } from './server.js';
import { StateBuilder } from './state.js';

const USAGE = `vise-dashboard - a read-only web panel for the runs of every vise process on this machine

Usage: vise-dashboard [start|stop|status|restart] [options]

Commands:
  start      Start the dashboard in the background (default)
  stop       Stop the running background dashboard
  status     Show whether the dashboard is running (exits 1 when stopped)
  restart    Stop and start the background dashboard

Options:
  --port <n>     port on 127.0.0.1 (default 8787)
  --home <dir>   the Vise home (default: VISE_HOME, else ~/.vise)
  --days <n>     how many days of runs to show (default 2)
  --foreground   stay attached to this terminal instead of daemonizing
  --json         print machine-readable JSON
  -h, --help     show this help
`;

function positive(value: string | undefined, fallback: number, name: string, integer: boolean, allowZero = false): number {
  if (value === undefined) return fallback;
  const n = Number(value);
  const valid = Number.isFinite(n) && (allowZero ? n >= 0 : n > 0) && (!integer || Number.isInteger(n));
  if (!valid) {
    process.stderr.write(`vise-dashboard: --${name} must be a ${allowZero ? 'non-negative' : 'positive'} ${integer ? 'integer' : 'number'}\n`);
    process.exit(2);
  }
  return n;
}

function emit(asJson: boolean, status: DaemonStatus): void {
  if (asJson) {
    process.stdout.write(JSON.stringify(status, null, 2) + '\n');
    return;
  }
  if (status.action === 'already_running') {
    process.stdout.write(`vise-dashboard: already running at ${status.url} (pid ${status.pid}, home ${status.home})\n`);
    return;
  }
  if (status.action === 'started') {
    process.stdout.write(`vise-dashboard: started at ${status.url} (pid ${status.pid}, home ${status.home}, log ${status.logFile})\n`);
    return;
  }
  if (status.action === 'stopped') {
    process.stdout.write(`vise-dashboard: stopped (pid ${status.pid}, port ${status.port})\n`);
    return;
  }
  if (status.action === 'not_running') {
    process.stdout.write(`vise-dashboard: not running (home ${status.home})\n`);
    return;
  }
  if (status.running) {
    process.stdout.write(`vise-dashboard: running at ${status.url} (pid ${status.pid}, home ${status.home}, since ${status.startedAt})\n`);
  } else {
    process.stdout.write(`vise-dashboard: stopped (home ${status.home})\n`);
  }
}

function serve(port: number, home: string, days: number, stateFile?: string, logFile?: string): void {
  const here = path.dirname(fileURLToPath(import.meta.url));
  const startedAt = new Date().toISOString();
  const server = createServer({
    builder: new StateBuilder({ home, days }),
    indexHtml: path.join(here, '..', 'static', 'index.html'),
    meta: { pid: process.pid, home, days, startedAt },
  });

  const cleanup = (): void => {
    if (stateFile) removeRecord(stateFile, process.pid);
  };
  const shutdown = (): void => {
    cleanup();
    server.close(() => process.exit(0));
    setTimeout(() => process.exit(0), 1000).unref();
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);
  process.on('exit', cleanup);

  server.on('error', (e) => {
    process.stderr.write(`vise-dashboard: ${e.message}\n`);
    cleanup();
    process.exit(1);
  });
  server.listen(port, '127.0.0.1', () => {
    const addr = server.address();
    const actualPort = typeof addr === 'object' && addr ? addr.port : port;
    if (stateFile) {
      writeRecord(stateFile, {
        pid: process.pid,
        port: actualPort,
        home,
        days,
        startedAt,
        logFile: logFile ?? '',
      });
    }
    process.stdout.write(`vise-dashboard: http://127.0.0.1:${actualPort}/  (home ${home}, last ${days} days)\n`);
  });
}

async function main(): Promise<void> {
  let values;
  let positionals;
  try {
    ({ values, positionals } = parseArgs({
      allowPositionals: true,
      options: {
        port: { type: 'string' },
        home: { type: 'string' },
        days: { type: 'string' },
        foreground: { type: 'boolean', short: 'f' },
        json: { type: 'boolean' },
        help: { type: 'boolean', short: 'h' },
        'state-file': { type: 'string' },
        'log-file': { type: 'string' },
        'state-dir': { type: 'string' },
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

  const command = positionals[0] ?? 'start';
  if (positionals.length > 1 || !['start', 'stop', 'status', 'restart', 'serve'].includes(command)) {
    process.stderr.write(`vise-dashboard: unknown command '${positionals.join(' ')}'\n\n${USAGE}`);
    process.exit(2);
  }

  const allowZeroPort = command === 'serve' || command === 'start' || command === 'restart';
  const port = positive(values.port, 8787, 'port', true, allowZeroPort);
  const days = positive(values.days, 2, 'days', false);
  const home = path.resolve(values.home ?? defaultHome());
  const asJson = values.json === true;
  const stateDir = values['state-dir'];
  const cliEntry = fileURLToPath(import.meta.url);

  if (command === 'serve' || (command === 'start' && values.foreground)) {
    serve(port, home, days, values['state-file'], values['log-file']);
    return;
  }

  try {
    if (command === 'status') {
      const st = await getStatus(home, stateDir);
      emit(asJson, st);
      process.exitCode = st.running ? 0 : 1;
      return;
    }

    if (command === 'stop') {
      const st = await stopDaemon(home, stateDir);
      emit(asJson, st);
      return;
    }

    if (command === 'restart') {
      await stopDaemon(home, stateDir);
      const st = await startDaemon({ cliEntry, home, port, days, stateDir });
      emit(asJson, st);
      return;
    }

    const st = await startDaemon({ cliEntry, home, port, days, stateDir });
    emit(asJson, st);
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e);
    if (asJson) {
      process.stdout.write(JSON.stringify({ running: false, error: message, home }, null, 2) + '\n');
    } else {
      process.stderr.write(`vise-dashboard: ${message}\n`);
    }
    process.exit(1);
  }
}

void main();
