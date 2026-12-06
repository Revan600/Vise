import fs from 'node:fs';
import http from 'node:http';
import { allowedJournal, readCard } from './runcard.js';
import type { State, StateBuilder } from './state.js';

// Several open pages polling at once share one build.
const STATE_REUSE_MS = 1000;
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

export function createServer({ builder, indexHtml }: ServerOptions): http.Server {
  let cached: { at: number; state: State } | null = null;
  const page = fs.readFileSync(indexHtml, 'utf8');

  return http.createServer((req, res) => {
    try {
      if (req.method !== 'GET' && req.method !== 'HEAD') return json(res, 405, { error: 'only GET' });
      if (!localHost(req)) return json(res, 403, { error: 'only local host names' });
      const url = new URL(req.url ?? '/', 'http://localhost');
      switch (url.pathname) {
        case '/':
        case '/index.html':
          return send(res, 200, 'text/html; charset=utf-8', page);
        case '/api/state': {
          const now = Date.now();
          if (!cached || now - cached.at >= STATE_REUSE_MS) cached = { at: now, state: builder.build() };
          return json(res, 200, cached.state);
        }
        case '/api/run': {
          const requested = url.searchParams.get('journal') ?? '';
          const file = allowedJournal(requested, builder.projectRoots());
          if (!file) return json(res, 403, { error: 'not a journal of a known project' });
          return json(res, 200, readCard(file));
        }
        default:
          return json(res, 404, { error: 'not found' });
      }
    } catch (e) {
      return json(res, 500, { error: e instanceof Error ? e.message : String(e) });
    }
  });
}
