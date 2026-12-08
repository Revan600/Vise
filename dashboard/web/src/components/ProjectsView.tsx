import { ArrowUpRight, FolderKanban } from 'lucide-react';
import { baseName, formatTime, usd } from '../format';
import type { ProjectRow } from '../types';

interface ProjectsViewProps {
  projects: ProjectRow[];
  onOpenProject: (root: string) => void;
}

export function ProjectsView({ projects, onOpenProject }: ProjectsViewProps) {
  const sorted = [...projects].sort((a, b) => b.running - a.running || (b.lastRun ?? '').localeCompare(a.lastRun ?? ''));

  return (
    <div className="flex-1 overflow-y-auto p-5">
      <div className="max-w-5xl mx-auto space-y-3">
        <h2 className="text-[12px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
          Projects ({sorted.length})
        </h2>

        {sorted.length === 0 ? (
          <div className="p-8 rounded-lg text-center text-[12px]" style={{ background: 'var(--surface)', border: '1px solid var(--border)', color: 'var(--fg-muted)' }}>
            No projects registered yet.
          </div>
        ) : (
          <div className="grid grid-cols-1 md:grid-cols-2 gap-3.5">
            {sorted.map((p) => {
              const ended = p.ok + p.notOk;
              const okPct = ended > 0 ? Math.round((p.ok / ended) * 100) : 0;
              return (
                <button
                  key={p.root}
                  type="button"
                  onClick={() => onOpenProject(p.root)}
                  className="text-left rounded-xl p-4 space-y-3 transition-colors cursor-pointer group"
                  style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
                >
                  <div className="flex items-start justify-between gap-2">
                    <div className="flex items-center gap-2 min-w-0">
                      <FolderKanban className="w-4 h-4 shrink-0" style={{ color: 'var(--accent)' }} />
                      <span className="font-semibold text-[14px] truncate">{baseName(p.root)}</span>
                      {p.running > 0 && (
                        <span
                          className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded-full text-[10px] mono font-semibold"
                          style={{ color: 'var(--accent)', background: 'var(--accent-soft)' }}
                        >
                          <span className="w-1.5 h-1.5 rounded-full live-dot" style={{ background: 'var(--accent)' }} />
                          {p.running} live
                        </span>
                      )}
                    </div>
                    <ArrowUpRight className="w-4 h-4 shrink-0 opacity-40 group-hover:opacity-100 transition-opacity" />
                  </div>

                  <div className="mono text-[11px] truncate" style={{ color: 'var(--fg-muted)' }} title={p.root}>
                    {p.root}
                  </div>

                  {/* Pass rate bar */}
                  <div className="space-y-1">
                    <div className="flex items-center justify-between text-[11px] mono nums">
                      <span style={{ color: 'var(--fg-secondary)' }}>
                        <span style={{ color: 'var(--ok)' }}>{p.ok} ok</span>
                        {' · '}
                        <span style={{ color: p.notOk > 0 ? 'var(--bad)' : 'var(--fg-muted)' }}>{p.notOk} fail</span>
                        {' · '}
                        <span>{p.runs} total</span>
                      </span>
                      <span className="font-semibold">{usd(p.costUsd)}</span>
                    </div>
                    {ended > 0 && (
                      <div className="h-1.5 rounded-full overflow-hidden flex" style={{ background: 'var(--border)' }}>
                        <div style={{ width: `${okPct}%`, background: 'var(--ok)' }} />
                        <div style={{ width: `${100 - okPct}%`, background: 'var(--bad)' }} />
                      </div>
                    )}
                  </div>

                  <div className="text-[11px] mono" style={{ color: 'var(--fg-muted)' }}>
                    {p.lastRun ? `Last run ${formatTime(p.lastRun)}` : 'No runs in window'}
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
}
