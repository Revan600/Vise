import fs from 'node:fs';
import http from 'node:http';
import { buildProviders } from './providers.js';
import { allowedFile, allowedJournal, readCard } from './runcard.js';
import type { Collected, StateBuilder, View } from './state.js';

// Several open pages polling at once share one build.
const REUSE_MS = 1000;
const MAX_DAYS = 366;
// The whole Host header: a local name and at most a port (no "[::1]evil.com", no "127.0.0.1:1@evil.com").
const LOCAL_HOST = /^(127\.0\.0\.1|localhost|\[::1\])(:\d{1,5})?$/i;
// Pages polling with many projects keep at most this many answers.
const MAX_REUSED = 64;

export interface ServerMeta {
  pid: number;
  home: string;
  days: number;
  startedAt: string;
}

export interface ServerOptions {
  builder: StateBuilder;
  indexHtml: string;
  meta?: ServerMeta;
}

function send(res: http.ServerResponse, status: number, type: string, body: string): void {
  res.writeHead(status, {
    'content-type': type,
    'cache-control': 'no-store',
    'x-content-type-options': 'nosniff',
    // The page and its own scripts only; no other site may frame it.
    'content-security-policy': "default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'",
    'x-frame-options': 'DENY',
    'referrer-policy': 'no-referrer',
  });
  res.end(body);
}

const json = (res: http.ServerResponse, status: number, value: unknown): void =>
  send(res, status, 'application/json; charset=utf-8', JSON.stringify(value));

// The page reads local files: refuse requests a foreign site makes through a rebound host name.
export function localHost(req: Pick<http.IncomingMessage, 'headers'>): boolean {
  return LOCAL_HOST.test(req.headers.host ?? '');
}

function view(url: URL): View | string {
  const v: View = {};
  const days = url.searchParams.get('days');
  if (days !== null) {
    const d = Number(days);
    if (!Number.isFinite(d) || d <= 0 || d > MAX_DAYS) return `days must be a number from 1 to ${MAX_DAYS}`;
    v.days = d;
  }
  v.project = url.searchParams.get('project') || null;
  return v;
}

/** Keeps a result for a moment per query, so several pages polling share it. */
class Reuse {
  private readonly items = new Map<string, { at: number; value: unknown }>();

  get(key: string, make: () => unknown): unknown {
    const now = Date.now();
    const hit = this.items.get(key);
    if (hit && now - hit.at < REUSE_MS) return hit.value;
    for (const [k, v] of this.items) if (now - v.at >= REUSE_MS) this.items.delete(k);
    const value = make();
    // Oldest first out: a Map keeps the order keys came in.
    while (this.items.size >= MAX_REUSED) this.items.delete(this.items.keys().next().value!);
    this.items.set(key, { at: now, value });
    return value;
  }
}

export function createServer({ builder, indexHtml, meta }: ServerOptions): http.Server {
  const page = fs.readFileSync(indexHtml, 'utf8');
  const reuse = new Reuse();

  return http.createServer(async (req, res) => {
    try {
      if (req.method !== 'GET' && req.method !== 'HEAD') return json(res, 405, { error: 'only GET' });
      if (!localHost(req)) return json(res, 403, { error: 'only local host names' });
      const url = new URL(req.url ?? '/', 'http://localhost');
      const v = view(url);
      if (typeof v === 'string') return json(res, 400, { error: v });
      const key = `${v.days ?? ''}|${v.project ?? ''}`;
      // The state and the providers of a view come from one reading of the home and the journals.
      const collected = (): Promise<Collected> => reuse.get(`collect|${key}`, () => builder.collect(v)) as Promise<Collected>;
      switch (url.pathname) {
        case '/':
        case '/index.html':
          return send(res, 200, 'text/html; charset=utf-8', page);
        case '/api/health':
          return json(res, 200, { ok: true, ...(meta ?? { pid: process.pid }) });
        case '/api/state':
          return json(res, 200, await reuse.get(`state|${key}`, async () => builder.state(await collected())));
        case '/api/providers':
          return json(res, 200, await reuse.get(`providers|${key}`, async () => buildProviders(await collected(), builder.isAlive)));
        case '/api/run': {
          const roots = builder.projectRoots();
          const file = allowedJournal(url.searchParams.get('journal') ?? '', roots);
          if (!file) return json(res, 403, { error: 'not a journal of a known project' });
          return json(res, 200, readCard(file, builder.isLive(file), (f) => allowedFile(f, roots)));
        }
        default:
          return json(res, 404, { error: 'not found' });
      }
    } catch (e) {
      // The reason goes to the console of whoever started the panel, not to the page.
      console.error(e);
      return json(res, 500, { error: 'internal error; see the panel\'s console' });
    }
  });
}
