import fs from 'node:fs';
import http from 'node:http';
import { BenchReader } from './bench.js';
import { pathKey } from './paths.js';
import { buildProviders } from './providers.js';
import { allowedFile, allowedJournal, readCard } from './runcard.js';
import type { StateBuilder, View } from './state.js';

// Several open pages polling at once share one build.
const REUSE_MS = 1000;
const MAX_DAYS = 366;
const LOCAL_HOSTS = new Set(['127.0.0.1', 'localhost', '[::1]']);

export interface ServerOptions {
  builder: StateBuilder;
  indexHtml: string;
}

function send(res: http.ServerResponse, status: number, type: string, body: string): void {
  res.writeHead(status, {
    'content-type': type,
    'cache-control': 'no-store',
    'x-content-type-options': 'nosniff',
  });
  res.end(body);
}

const json = (res: http.ServerResponse, status: number, value: unknown): void =>
  send(res, status, 'application/json; charset=utf-8', JSON.stringify(value));

// The page reads local files: refuse requests a foreign site makes through a rebound host name.
function localHost(req: http.IncomingMessage): boolean {
  const host = req.headers.host ?? '';
  const name = host.startsWith('[') ? host.slice(0, host.indexOf(']') + 1) : host.split(':')[0];
  return LOCAL_HOSTS.has(name);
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
    this.items.set(key, { at: now, value });
    return value;
  }
}

export function createServer({ builder, indexHtml }: ServerOptions): http.Server {
  const page = fs.readFileSync(indexHtml, 'utf8');
  const bench = new BenchReader();
  const reuse = new Reuse();

  return http.createServer((req, res) => {
    try {
      if (req.method !== 'GET' && req.method !== 'HEAD') return json(res, 405, { error: 'only GET' });
      if (!localHost(req)) return json(res, 403, { error: 'only local host names' });
      const url = new URL(req.url ?? '/', 'http://localhost');
      const v = view(url);
      if (typeof v === 'string') return json(res, 400, { error: v });
      const key = `${v.days ?? ''}|${v.project ?? ''}`;
      switch (url.pathname) {
        case '/':
        case '/index.html':
          return send(res, 200, 'text/html; charset=utf-8', page);
        case '/api/state':
          return json(res, 200, reuse.get(`state|${key}`, () => builder.build(v)));
        case '/api/providers':
          return json(res, 200, reuse.get(`providers|${key}`, () => buildProviders(builder.collect(v), builder.isAlive)));
        case '/api/bench': {
          const roots = builder.projectRoots();
          const chosen = v.project ? roots.filter((r) => pathKey(r) === pathKey(v.project!)) : roots;
          if (v.project && chosen.length === 0) return json(res, 403, { error: 'not a known project' });
          return json(res, 200, reuse.get(`bench|${key}`, () => bench.read(chosen)));
        }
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
      return json(res, 500, { error: e instanceof Error ? e.message : String(e) });
    }
  });
}
