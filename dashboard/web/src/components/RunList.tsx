import { useMemo, type RefObject } from 'react';
import { CornerDownRight, Search, X } from 'lucide-react';
import { baseName, dur, kTok, shortTime, statusLabel, usd, zoneLabel } from '../format';
import type { RunRow } from '../types';
import { ModePill, StatusDot } from './StatusBadge';

export type StatusFilter = 'all' | 'running' | 'ok' | 'notok' | 'silent';

export interface GroupedRun {
  row: RunRow;
  children: RunRow[];
}

export function groupRuns(rows: RunRow[]): GroupedRun[] {
  const byJournal = new Map(rows.map((r) => [r.journal, r]));
  const kids = new Map<string, RunRow[]>();
  const tops: RunRow[] = [];

  for (const r of rows) {
    if (r.parent && byJournal.has(r.parent)) {
      const list = kids.get(r.parent) ?? [];
      list.push(r);
      kids.set(r.parent, list);
    } else {
      tops.push(r);
    }
  }

  return tops.map((row) => ({
    row,
    children: (kids.get(row.journal) ?? []).sort((a, b) => a.start.localeCompare(b.start)),
  }));
}

interface RunListProps {
  runs: RunRow[];
  selectedJournal: string | null;
  onSelect: (journal: string) => void;
  search: string;
  onSearch: (v: string) => void;
  statusFilter: StatusFilter;
  onStatusFilter: (v: StatusFilter) => void;
  providerFilter: string;
  onProviderFilter: (v: string) => void;
  searchRef: RefObject<HTMLInputElement | null>;
}

export function RunList({
  runs, selectedJournal, onSelect, search, onSearch, statusFilter, onStatusFilter, providerFilter, onProviderFilter, searchRef,
}: RunListProps) {
  const providers = useMemo(
    () => [...new Set(runs.map((r) => r.provider).filter((p): p is string => Boolean(p)))].sort(),
    [runs],
  );

  const counts = useMemo(() => {
    let live = 0, ok = 0, notok = 0, silent = 0;
    for (const r of runs) {
      if (r.parent !== null) continue;
      if (r.status === 'running') live++;
      else if (r.status === 'ended' && r.endStatus === 'ok') ok++;
      else if (r.status === 'ended') notok++;
      else if (r.status === 'silent') silent++;
    }
    return { all: runs.filter((r) => r.parent === null).length, live, ok, notok, silent };
  }, [runs]);

  const filteredGroups = useMemo(() => {
    const q = search.trim().toLowerCase();
    const matchesRow = (r: RunRow): boolean => {
      if (providerFilter && r.provider !== providerFilter) return false;
      if (statusFilter === 'running' && r.status !== 'running') return false;
      if (statusFilter === 'ok' && !(r.status === 'ended' && r.endStatus === 'ok')) return false;
      if (statusFilter === 'notok' && !(r.status === 'ended' && r.endStatus !== 'ok')) return false;
      if (statusFilter === 'silent' && r.status !== 'silent') return false;
      if (!q) return true;
      const hay = [zoneLabel(r), baseName(r.project), r.provider, r.model, r.mode, r.doing, r.endStatus, r.status]
        .filter(Boolean)
        .join(' ')
        .toLowerCase();
      return hay.includes(q);
    };

    const allGroups = groupRuns(runs);
    const matched: GroupedRun[] = [];
    for (const g of allGroups) {
      const parentOk = matchesRow(g.row);
      const matchingKids = g.children.filter(matchesRow);
      if (parentOk || matchingKids.length > 0) {
        matched.push({ row: g.row, children: parentOk ? g.children : matchingKids });
      }
    }
    return matched;
  }, [runs, search, statusFilter, providerFilter]);

  const activeGroups = useMemo(
    () => filteredGroups.filter((g) => g.row.status === 'running' || g.children.some((c) => c.status === 'running')),
    [filteredGroups],
  );
  const recentGroups = useMemo(
    () => filteredGroups.filter((g) => g.row.status !== 'running' && !g.children.some((c) => c.status === 'running')),
    [filteredGroups],
  );

  const renderGroup = (g: GroupedRun) => {
    const r = g.row;
    const isSelected = r.journal === selectedJournal;
    const isLive = r.status === 'running';
    return (
      <div key={r.journal}>
        <button
          type="button"
          onClick={() => onSelect(r.journal)}
          className="w-full text-left px-3 py-2.5 transition-colors cursor-pointer block"
          style={{
            background: isSelected ? 'var(--active)' : 'transparent',
            borderBottom: g.children.length === 0 ? '1px solid var(--border)' : 'none',
            borderLeft: isSelected ? '3px solid var(--accent)' : '3px solid transparent',
          }}
        >
          {/* Row 1: status dot + zone + mode + cost */}
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-2 min-w-0">
              <StatusDot status={r.status} endStatus={r.endStatus} />
              <span className="font-semibold text-[13px] truncate" title={zoneLabel(r)}>
                {zoneLabel(r)}
              </span>
              <ModePill mode={r.mode} review={r.reviewRun} />
            </div>
            <span className="text-[12px] mono nums font-medium shrink-0" style={{ color: 'var(--fg)' }}>
              {usd(r.costUsd)}
            </span>
          </div>

          {/* Row 2: project + provider + steps + context + time */}
          <div className="flex items-center justify-between gap-2 mt-1 text-[11px]" style={{ color: 'var(--fg-secondary)' }}>
            <div className="flex items-center gap-1.5 min-w-0 truncate">
              <span className="truncate font-medium" title={r.project}>{baseName(r.project)}</span>
              {r.provider && (
                <>
                  <span style={{ color: 'var(--fg-muted)' }}>·</span>
                  <span className="mono truncate">{r.provider}</span>
                </>
              )}
              <span style={{ color: 'var(--fg-muted)' }}>·</span>
              <span className="mono nums shrink-0">{r.steps}st</span>
              {r.context && (
                <>
                  <span style={{ color: 'var(--fg-muted)' }}>·</span>
                  <span className="mono nums shrink-0" title={`Peak ${kTok(r.context.peak)}`}>
                    {kTok(r.context.now)}
                  </span>
                </>
              )}
            </div>
            <span className="mono nums shrink-0" style={{ color: 'var(--fg-muted)' }}>
              {isLive ? dur(r.wallMs ?? (Date.now() - Date.parse(r.start))) : shortTime(r.start)}
            </span>
          </div>

          {/* Row 3: live activity or tags */}
          {(r.doing || r.waitingSeat || r.trims > 0 || r.compactions > 0 || (r.status !== 'running' && r.endStatus !== 'ok')) && (
            <div className="flex items-center gap-1.5 mt-1.5 flex-wrap">
              {r.waitingSeat && (
                <span className="px-1.5 py-0 rounded text-[10px] mono font-medium" style={{ color: 'var(--warn)', background: 'var(--warn-soft)' }}>
                  seat wait
                </span>
              )}
              {r.status !== 'running' && r.endStatus !== 'ok' && (
                <span
                  className="px-1.5 py-0 rounded text-[10px] mono font-medium"
                  style={
                    r.status === 'silent' || r.status === 'unsupported'
                      ? { color: 'var(--warn)', background: 'var(--warn-soft)' }
                      : { color: 'var(--bad)', background: 'var(--bad-soft)' }
                  }
                >
                  {statusLabel(r)}
                </span>
              )}
              {r.trims > 0 && (
                <span className="px-1.5 py-0 rounded text-[10px] mono" style={{ color: 'var(--warn)', background: 'var(--warn-soft)' }}>
                  {r.trims} trim
                </span>
              )}
              {r.compactions > 0 && (
                <span className="px-1.5 py-0 rounded text-[10px] mono" style={{ color: 'var(--ok)', background: 'var(--ok-soft)' }}>
                  {r.compactions} compact
                </span>
              )}
              {r.doing && (
                <span className="text-[11px] mono truncate" style={{ color: 'var(--fg-muted)' }}>
                  {r.doing}
                </span>
              )}
            </div>
          )}
        </button>

        {/* Nested reviewer rounds */}
        {g.children.length > 0 && (
          <div style={{ borderBottom: '1px solid var(--border)', background: 'var(--elevated)' }}>
            {g.children.map((c) => {
              const childSel = c.journal === selectedJournal;
              return (
                <button
                  key={c.journal}
                  type="button"
                  onClick={() => onSelect(c.journal)}
                  className="w-full text-left pl-6 pr-3 py-1.5 flex items-center justify-between gap-2 text-[11px] transition-colors cursor-pointer"
                  style={{
                    background: childSel ? 'var(--active)' : 'transparent',
                    borderLeft: childSel ? '3px solid var(--review)' : '3px solid transparent',
                    borderTop: '1px dashed var(--border)',
                  }}
                >
                  <div className="flex items-center gap-1.5 min-w-0">
                    <CornerDownRight className="w-3 h-3 shrink-0" style={{ color: 'var(--fg-muted)' }} />
                    <StatusDot status={c.status} endStatus={c.endStatus} />
                    <span className="font-medium mono" style={{ color: 'var(--review)' }}>
                      review {c.round != null ? `r${c.round}` : ''}
                    </span>
                    {c.provider && <span className="mono truncate" style={{ color: 'var(--fg-muted)' }}>{c.provider}</span>}
                    {c.doing && c.status === 'running' && (
                      <span className="mono truncate" style={{ color: 'var(--fg-muted)' }}>· {c.doing}</span>
                    )}
                  </div>
                  <div className="flex items-center gap-2 mono nums shrink-0" style={{ color: 'var(--fg-secondary)' }}>
                    <span>{c.steps}st</span>
                    <span>{usd(c.costUsd)}</span>
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </div>
    );
  };

  return (
    <aside
      className="flex flex-col h-full w-full md:w-[360px] lg:w-[400px] shrink-0 overflow-hidden"
      style={{ background: 'var(--surface)', borderRight: '1px solid var(--border)' }}
    >
      {/* Search + filter controls */}
      <div className="p-2.5 space-y-2 shrink-0" style={{ borderBottom: '1px solid var(--border)' }}>
        <div className="relative">
          <Search className="w-3.5 h-3.5 absolute left-2.5 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: 'var(--fg-muted)' }} />
          <input
            ref={searchRef}
            type="text"
            value={search}
            onChange={(e) => onSearch(e.target.value)}
            placeholder="Filter runs… (press /)"
            className="w-full h-8 pl-8 pr-7 rounded-md text-[12px] outline-none"
            style={{ background: 'var(--bg)', color: 'var(--fg)', border: '1px solid var(--border)' }}
          />
          {search && (
            <button
              type="button"
              onClick={() => onSearch('')}
              className="absolute right-2 top-1/2 -translate-y-1/2 cursor-pointer"
              style={{ color: 'var(--fg-muted)' }}
              aria-label="Clear search"
            >
              <X className="w-3.5 h-3.5" />
            </button>
          )}
        </div>

        <div className="flex items-center justify-between gap-1.5">
          <div className="flex items-center gap-1 overflow-x-auto">
            {(
              [
                { id: 'all', label: 'All', count: counts.all },
                { id: 'running', label: 'Live', count: counts.live },
                { id: 'ok', label: 'OK', count: counts.ok },
                { id: 'notok', label: 'Fail', count: counts.notok },
                { id: 'silent', label: 'Silent', count: counts.silent },
              ] as const
            ).map((f) => {
              const on = statusFilter === f.id;
              return (
                <button
                  key={f.id}
                  type="button"
                  onClick={() => onStatusFilter(f.id)}
                  className="inline-flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-medium cursor-pointer transition-colors shrink-0"
                  style={
                    on
                      ? { background: 'var(--accent-soft)', color: 'var(--accent)' }
                      : { color: 'var(--fg-secondary)' }
                  }
                >
                  <span>{f.label}</span>
                  {f.count > 0 && <span className="mono nums text-[10px] opacity-75">{f.count}</span>}
                </button>
              );
            })}
          </div>

          {providers.length > 1 && (
            <select
              aria-label="Filter by provider"
              value={providerFilter}
              onChange={(e) => onProviderFilter(e.target.value)}
              className="h-6 px-1.5 rounded text-[11px] mono outline-none cursor-pointer max-w-[105px] truncate"
              style={{ background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
            >
              <option value="">Provider</option>
              {providers.map((p) => <option key={p} value={p}>{p}</option>)}
            </select>
          )}
        </div>
      </div>

      {/* Scrollable list */}
      <div className="flex-1 overflow-y-auto">
        {filteredGroups.length === 0 ? (
          <div className="p-8 text-center text-[12px]" style={{ color: 'var(--fg-muted)' }}>
            No runs match the current filters.
          </div>
        ) : (
          <>
            {activeGroups.length > 0 && (
              <div>
                <div
                  className="sticky top-0 z-10 px-3 py-1 text-[10px] font-semibold uppercase tracking-wider flex items-center justify-between"
                  style={{ background: 'var(--elevated)', color: 'var(--accent)', borderBottom: '1px solid var(--border)' }}
                >
                  <span>Running now</span>
                  <span className="mono nums">{activeGroups.length}</span>
                </div>
                {activeGroups.map(renderGroup)}
              </div>
            )}

            {recentGroups.length > 0 && (
              <div>
                <div
                  className="sticky top-0 z-10 px-3 py-1 text-[10px] font-semibold uppercase tracking-wider flex items-center justify-between"
                  style={{ background: 'var(--elevated)', color: 'var(--fg-muted)', borderBottom: '1px solid var(--border)' }}
                >
                  <span>Recent</span>
                  <span className="mono nums">{recentGroups.length}</span>
                </div>
                {recentGroups.map(renderGroup)}
              </div>
            )}
          </>
        )}
      </div>

      {/* Keyboard hint footer */}
      <div
        className="hidden md:flex items-center justify-between px-3 py-1.5 text-[10px] mono shrink-0"
        style={{ background: 'var(--elevated)', color: 'var(--fg-muted)', borderTop: '1px solid var(--border)' }}
      >
        <span>j / k navigate · / search</span>
        <span className="nums">{filteredGroups.length} runs</span>
      </div>
    </aside>
  );
}
