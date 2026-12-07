import { spawn } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { pathKey } from './paths.js';
import { processAlive, startedAfter } from './state.js';

export interface DaemonRecord {
  pid: number;
  port: number;
  home: string;
  days: number;
  startedAt: string;
  logFile: string;
}

export interface DaemonStatus {
  running: boolean;
  action?: 'started' | 'already_running' | 'stopped' | 'not_running';
  url?: string;
  pid?: number;
  port?: number;
  home: string;
  days?: number;
  startedAt?: string;
  logFile?: string;
}

export interface DaemonPaths {
  stateFile: string;
  logFile: string;
}

export function daemonPaths(home: string, stateDir: string = path.join(os.tmpdir(), 'vise-dashboard')): DaemonPaths {
  const key = crypto.createHash('sha256').update(pathKey(path.resolve(home))).digest('hex').slice(0, 12);
  return {
    stateFile: path.join(stateDir, `${key}.json`),
    logFile: path.join(stateDir, `${key}.log`),
  };
}

export function readRecord(stateFile: string): DaemonRecord | null {
  try {
    const raw = JSON.parse(fs.readFileSync(stateFile, 'utf8')) as Partial<DaemonRecord>;
    if (typeof raw.pid !== 'number' || typeof raw.port !== 'number' || typeof raw.home !== 'string') return null;
    return {
      pid: raw.pid,
      port: raw.port,
      home: raw.home,
      days: typeof raw.days === 'number' ? raw.days : 2,
      startedAt: typeof raw.startedAt === 'string' ? raw.startedAt : '',
      logFile: typeof raw.logFile === 'string' ? raw.logFile : '',
    };
  } catch {
    return null;
  }
}

export function writeRecord(stateFile: string, record: DaemonRecord): void {
  fs.mkdirSync(path.dirname(stateFile), { recursive: true });
  const tmp = `${stateFile}.${process.pid}.${Date.now()}.tmp`;
  fs.writeFileSync(tmp, JSON.stringify(record, null, 2) + '\n', 'utf8');
  fs.renameSync(tmp, stateFile);
}

export function removeRecord(stateFile: string, onlyIfPid?: number): void {
  if (onlyIfPid !== undefined) {
    const cur = readRecord(stateFile);
    if (cur && cur.pid !== onlyIfPid) return;
  }
  try {
    fs.unlinkSync(stateFile);
  } catch {
  }
}

export function probeHealth(port: number, timeoutMs = 600): Promise<{ ok: boolean; pid?: number; home?: string } | null> {
  return new Promise((resolve) => {
    const req = http.get({ host: '127.0.0.1', port, path: '/api/health', timeout: timeoutMs }, (res) => {
      const chunks: Buffer[] = [];
      res.on('data', (c: Buffer) => chunks.push(c));
      res.on('end', () => {
        if (res.statusCode !== 200) return resolve(null);
        try {
          resolve(JSON.parse(Buffer.concat(chunks).toString('utf8')) as { ok: boolean; pid?: number; home?: string });
        } catch {
          resolve(null);
        }
      });
    });
    req.on('error', () => resolve(null));
    req.on('timeout', () => {
      req.destroy();
      resolve(null);
    });
  });
}

async function isDaemonLive(record: DaemonRecord): Promise<boolean> {
  if (!processAlive(record.pid)) return false;
  if (record.startedAt && startedAfter(record.pid, record.startedAt)) return false;
  const health = await probeHealth(record.port);
  return health?.ok === true && health.pid === record.pid;
}

export async function getStatus(home: string, stateDir?: string): Promise<DaemonStatus> {
  const { stateFile } = daemonPaths(home, stateDir);
  const record = readRecord(stateFile);
  if (!record) return { running: false, home };
  if (!(await isDaemonLive(record))) {
    removeRecord(stateFile, record.pid);
    return { running: false, home };
  }
  return {
    running: true,
    url: `http://127.0.0.1:${record.port}/`,
    pid: record.pid,
    port: record.port,
    home: record.home,
    days: record.days,
    startedAt: record.startedAt,
    logFile: record.logFile,
  };
}

export interface StartOptions {
  cliEntry: string;
  home: string;
  port: number;
  days: number;
  stateDir?: string;
}

export async function startDaemon(opts: StartOptions): Promise<DaemonStatus> {
  const existing = await getStatus(opts.home, opts.stateDir);
  if (existing.running) {
    return { ...existing, action: 'already_running' };
  }

  const { stateFile, logFile } = daemonPaths(opts.home, opts.stateDir);
  fs.mkdirSync(path.dirname(logFile), { recursive: true });
  const logFd = fs.openSync(logFile, 'w');
  let child;
  try {
    const args = [
      opts.cliEntry,
      'serve',
      '--port', String(opts.port),
      '--home', opts.home,
      '--days', String(opts.days),
      '--state-file', stateFile,
      '--log-file', logFile,
    ];
    child = spawn(process.execPath, args, {
      detached: true,
      stdio: ['ignore', logFd, logFd],
      windowsHide: true,
    });
    child.unref();
  } finally {
    fs.closeSync(logFd);
  }

  const pid = child.pid;
  if (!pid) {
    throw new Error('failed to start background dashboard process');
  }

  const deadline = Date.now() + 8_000;
  while (Date.now() < deadline) {
    await sleep(80);
    const record = readRecord(stateFile);
    if (record && record.pid === pid) {
      const health = await probeHealth(record.port);
      if (health?.ok && health.pid === pid) {
        return {
          running: true,
          action: 'started',
          url: `http://127.0.0.1:${record.port}/`,
          pid: record.pid,
          port: record.port,
          home: record.home,
          days: record.days,
          startedAt: record.startedAt,
          logFile,
        };
      }
    }

    if (!processAlive(pid)) {
      const log = readLogTail(logFile);
      throw new Error(log || `background dashboard exited immediately (pid ${pid})`);
    }
  }

  const log = readLogTail(logFile);
  throw new Error(log || `timed out waiting for dashboard on 127.0.0.1:${opts.port}`);
}

export async function stopDaemon(home: string, stateDir?: string): Promise<DaemonStatus> {
  const { stateFile } = daemonPaths(home, stateDir);
  const record = readRecord(stateFile);
  if (!record || !(await isDaemonLive(record))) {
    if (record) removeRecord(stateFile, record.pid);
    return { running: false, action: 'not_running', home };
  }

  try {
    process.kill(record.pid, 'SIGTERM');
  } catch {
  }

  const deadline = Date.now() + 4_000;
  while (Date.now() < deadline && processAlive(record.pid)) {
    await sleep(60);
  }

  if (processAlive(record.pid)) {
    try {
      process.kill(record.pid, 'SIGKILL');
    } catch {
    }
  }

  removeRecord(stateFile, record.pid);
  return {
    running: false,
    action: 'stopped',
    pid: record.pid,
    port: record.port,
    home: record.home,
  };
}

function readLogTail(logFile: string): string {
  try {
    return fs.readFileSync(logFile, 'utf8').trim().slice(-600);
  } catch {
    return '';
  }
}

const sleep = (ms: number): Promise<void> => new Promise((r) => setTimeout(r, ms));
