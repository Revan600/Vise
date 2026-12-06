import { safeName } from './contract.js';
import { type Tokens } from './journal.js';
import { type Collected, cacheHit } from './state.js';

const MINUTE_MS = 60_000;

export interface ProviderRow {
  name: string;
  /** Not in providers.json: seen in journals, seats or ledgers only. */
  configured: boolean;
  enabled: boolean;
  reviewOnly: boolean;
  seatsTaken: number;
  /** 0: no limit of runs at once. */
  maxConcurrent: number;
  rpm: { used: number; limit: number } | null;
  tpm: { used: number; limit: number } | null;
  rpd: { used: number; limit: number } | null;
  /** The ledger's format is not known. */
  rateUnsupported: string | null;
  cooling: { until: string; reason: string } | null;
  runs: number;
  steps: number;
  costUsd: number;
  cacheHit: number | null;
}

function utcDay(d: Date): number {
  return d.getUTCFullYear() * 10_000 + (d.getUTCMonth() + 1) * 100 + d.getUTCDate();
}

/** One row a provider: from providers.json, plus every provider the window's journals, seats or ledgers name. */
export function buildProviders(c: Collected, isAlive: (pid: number) => boolean): ProviderRow[] {
  const { snap, now } = c;
  const rows = new Map<string, ProviderRow>();
  const tokens = new Map<string, Tokens>();
  const get = (name: string): ProviderRow => {
    const key = name.toLowerCase();
    let r = rows.get(key);
    if (!r) {
      r = {
        name,
        configured: false,
        enabled: true,
        reviewOnly: false,
        seatsTaken: 0,
        maxConcurrent: 0,
        rpm: null,
        tpm: null,
        rpd: null,
        rateUnsupported: null,
        cooling: null,
        runs: 0,
        steps: 0,
        costUsd: 0,
        cacheHit: null,
      };
      rows.set(key, r);
    }
    return r;
  };

  for (const p of snap.providers?.value ?? []) {
    const r = get(p.name);
    r.configured = true;
    r.enabled = p.enabled;
    r.reviewOnly = p.reviewOnly;
    r.maxConcurrent = p.maxConcurrent;
    r.rpm = p.rpm > 0 ? { used: 0, limit: p.rpm } : null;
    r.tpm = p.tpm > 0 ? { used: 0, limit: p.tpm } : null;
    r.rpd = p.rpd > 0 ? { used: 0, limit: p.rpd } : null;
  }

  for (const s of snap.seats) {
    if (s.value && isAlive(s.value.pid)) get(s.value.provider).seatsTaken++;
  }

  const bySafe = new Map([...rows.values()].map((r) => [safeName(r.name).toLowerCase(), r]));
  const nowMs = now.getTime();
  for (const ledger of snap.rates) {
    const r = bySafe.get(ledger.name.toLowerCase()) ?? get(ledger.name);
    if (ledger.unsupported) {
      r.rateUnsupported = ledger.unsupported;
      continue;
    }
    const l = ledger.value!;
    let requests = 0;
    let used = 0;
    for (const q of l.requests) {
      if (q.atMs > nowMs - MINUTE_MS) {
        requests++;
        used += q.inputTokens;
      }
    }
    r.rpm = { used: requests, limit: r.rpm?.limit ?? 0 };
    r.tpm = { used, limit: r.tpm?.limit ?? 0 };
    r.rpd = { used: l.day === utcDay(now) ? l.dayRequests : 0, limit: r.rpd?.limit ?? 0 };
  }

  const nowSec = nowMs / 1000;
  for (const cd of snap.health?.value ?? []) {
    if (cd.until > nowSec) get(cd.provider).cooling = { until: new Date(cd.until * 1000).toISOString(), reason: cd.reason };
  }

  // Window figures by the provider that served each step; a run counts for every provider it used.
  for (const run of c.rows) {
    const s = c.summaries.get(run.journal);
    if (!s || s.unsupported) continue;
    const used = new Set<string>();
    for (const [name, v] of Object.entries(s.byProvider)) {
      const r = get(name);
      r.steps += v.steps;
      r.costUsd += v.costUsd;
      const key = r.name.toLowerCase();
      used.add(key);
      const t = tokens.get(key) ?? { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 };
      t.input += v.tokens.input;
      t.cacheRead += v.tokens.cacheRead;
      t.cacheWrite += v.tokens.cacheWrite;
      tokens.set(key, t);
    }
    for (const p of s.providerPath) used.add(get(p.provider).name.toLowerCase());
    for (const key of used) rows.get(key)!.runs++;
  }
  for (const [key, t] of tokens) rows.get(key)!.cacheHit = cacheHit(t);

  return [...rows.values()].sort((a, b) => Number(b.configured) - Number(a.configured) || a.name.localeCompare(b.name));
}
