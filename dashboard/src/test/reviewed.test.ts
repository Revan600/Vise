import assert from 'node:assert/strict';
import { test } from 'node:test';
import { parseJsonc, parseProviders } from '../contract.js';
import { applyEvent, newSummary, parseEvent } from '../journal.js';
import { localHost } from '../server.js';
import { NOW, ev } from './fixture.js';

test('a provider named like a property of every object is counted like any other', () => {
  const s = newSummary();
  applyEvent(s, parseEvent(JSON.stringify(ev.session(NOW, 'constructor')))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.response(NOW, 1, 0.5)))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.session(NOW, '__proto__')))!);
  applyEvent(s, parseEvent(JSON.stringify(ev.response(NOW, 2, 0.25)))!);

  assert.equal(s.byProvider['constructor'].steps, 1);
  assert.equal(s.byProvider['__proto__'].costUsd, 0.25);
  assert.equal(({} as Record<string, unknown>)['costUsd'], undefined);
});

test('providers.json is read with comments and trailing commas, as Vise reads it', () => {
  const text = `{
    // the pool
    "providers": [
      { "name": "a//b", "url": "http://x/*not a comment*/", "maxConcurrent": 2, }, /* last one */
    ],
  }`;

  assert.deepEqual(parseProviders(Buffer.from(text)).map((p) => [p.name, p.maxConcurrent]), [['a//b', 2]]);
  assert.deepEqual(parseJsonc('{"s": "a, ]"}'), { s: 'a, ]' });
});

test('only a local host name with at most a port is local', () => {
  const local = (host: string): boolean => localHost({ headers: { host } });

  for (const ok of ['127.0.0.1', '127.0.0.1:8787', 'localhost:8787', '[::1]:8787', 'LOCALHOST']) assert.ok(local(ok), ok);
  for (const bad of ['[::1]evil.com', '127.0.0.1:8787@evil.com', 'evil.com', '127.0.0.1.evil.com', 'localhost:80:81', '']) assert.ok(!local(bad), bad);
});
