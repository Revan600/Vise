import type { RunRow, Tokens } from './types';

export function usd(v: number | null | undefined): string {
  const n = v || 0;
  return '$' + n.toFixed(n >= 100 ? 0 : n >= 1 ? 2 : n >= 0.01 ? 3 : 4);
}

export function pct(v: number | null | undefined): string {
  return v == null ? '—' : Math.round(v * 100) + '%';
}

export function kTok(n: number | null | undefined): string {
  const v = n || 0;
  if (v >= 1e6) return (v / 1e6).toFixed(1) + 'M';
  if (v >= 1e3) return (v / 1e3).toFixed(v >= 1e4 ? 0 : 1) + 'k';
  return String(Math.round(v));
}

export function dur(ms: number | null | undefined): string {
  if (ms == null || ms < 0) return '—';
  const s = Math.round(ms / 1000);
  if (s < 60) return s + 's';
  const m = Math.floor(s / 60);
  if (m < 60) return `${m}m ${s % 60}s`;
  const h = Math.floor(m / 60);
  return h < 48 ? `${h}h ${m % 60}m` : `${Math.floor(h / 24)}d ${h % 24}h`;
}

export function formatTime(iso: string | null | undefined): string {
  if (!iso) return '';
  const d = new Date(iso);
  const now = new Date();
  const t = d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  return d.toDateString() === now.toDateString()
    ? t
    : d.toLocaleDateString([], { month: 'short', day: 'numeric' }) + ' ' + t;
}

export function shortTime(iso: string | null | undefined): string {
  if (!iso) return '';
  const d = new Date(iso);
  const now = new Date();
  const t = d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  return d.toDateString() === now.toDateString()
    ? t
    : d.toLocaleDateString([], { month: 'short', day: 'numeric' }) + ' ' + t;
}

export function baseName(p: string | null | undefined): string {
  return (p || '').replace(/[\\/]+$/, '').split(/[\\/]/).pop() || '';
}

export function zoneLabel(r: Pick<RunRow, 'zone' | 'round'>): string {
  if (r.round == null) return r.zone;
  const z = r.zone.endsWith('/review') ? r.zone : `${r.zone}/review`;
  return r.round > 1 ? `${z} #${r.round}` : z;
}

export function cacheRatio(t: Tokens | null | undefined): number | null {
  if (!t) return null;
  const total = t.input + t.cacheRead + t.cacheWrite;
  return total > 0 ? t.cacheRead / total : null;
}

export function statusTone(status: string, endStatus?: string | null): 'running' | 'ok' | 'bad' | 'warn' {
  const s = status === 'ended' ? (endStatus || 'ended') : status;
  if (s === 'running') return 'running';
  if (s === 'ok') return 'ok';
  if (s === 'silent' || s.startsWith('unsupported')) return 'warn';
  return 'bad';
}

export function statusLabel(r: Pick<RunRow, 'status' | 'endStatus' | 'silentMs'>): string {
  if (r.status === 'ended') return r.endStatus || 'ended';
  if (r.status === 'silent') return `silent ${dur(r.silentMs)}`;
  if (r.status === 'unsupported') return 'unsupported';
  return 'running';
}

export function niceMax(v: number): number {
  if (v <= 0) return 1;
  const p = Math.pow(10, Math.floor(Math.log10(v)));
  for (const m of [1, 2, 5, 10]) {
    if (v <= m * p) return m * p;
  }
  return 10 * p;
}

export function summarizeToolInput(raw: string | undefined): string {
  if (!raw) return '';
  try {
    const obj = JSON.parse(raw) as Record<string, unknown>;
    const parts: string[] = [];
    for (const key of ['path', 'symbol', 'pattern', 'glob', 'command', 'selection', 'query', 'section']) {
      if (typeof obj[key] === 'string' && obj[key]) {
        parts.push(`${key}=${obj[key]}`);
      }
    }
    if (typeof obj.start_line === 'number') {
      parts.push(`L${obj.start_line}${typeof obj.end_line === 'number' ? `-${obj.end_line}` : ''}`);
    }
    if (Array.isArray(obj.more) && obj.more.length > 0) {
      parts.push(`+${obj.more.length} more`);
    }
    if (Array.isArray(obj.more_patterns) && obj.more_patterns.length > 0) {
      parts.push(`+${obj.more_patterns.length} patterns`);
    }
    if (parts.length > 0) return parts.join('  ');
  } catch {
    // Fallback to raw preview below.
  }
  return raw.length > 140 ? raw.slice(0, 140) + '…' : raw;
}
