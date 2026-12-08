import { Activity, AlertTriangle, Cpu, FolderKanban, Moon, Sun, WifiOff } from 'lucide-react';
import { baseName, formatTime, pct, usd } from '../format';
import type { DashboardState } from '../types';

export type NavTab = 'runs' | 'providers' | 'projects';

interface TopBarProps {
  tab: NavTab;
  onTab: (tab: NavTab) => void;
  state: DashboardState | null;
  days: string;
  onDays: (days: string) => void;
  project: string;
  onProject: (project: string) => void;
  dark: boolean;
  onToggleTheme: () => void;
  disconnected: boolean;
}

export function TopBar({
  tab, onTab, state, days, onDays, project, onProject, dark, onToggleTheme, disconnected,
}: TopBarProps) {
  const k = state?.kpis;
  const coolingCount = state?.cooling.length ?? 0;

  return (
    <div className="shrink-0" style={{ background: 'var(--surface)', borderBottom: '1px solid var(--border)' }}>
      {/* Primary header */}
      <header className="flex items-center justify-between gap-3 px-4 h-12">
        <div className="flex items-center gap-4 min-w-0">
          {/* Brand */}
          <div className="flex items-center gap-2 shrink-0">
            <svg viewBox="0 0 64 64" className="w-6 h-6 rounded-md" fill="none" aria-hidden="true">
              <rect width="64" height="64" rx="12" fill="#12141b" />
              <path fill="#f2f2f4" fillOpacity=".82" d="M10 12h9v5h-4v30h4v5h-9V12Zm44 0h-9v5h4v30h-4v5h9V12Z" />
              <path fill="#f2f2f4" d="M19 18h7l8 28h-6.6L19 18Z" />
              <path fill="#3b82f6" d="M45 18h-7l-4.8 16.5 3.1 10L45 18Z" />
            </svg>
            <span className="font-semibold text-[14px] tracking-tight">Vise</span>
            {disconnected ? (
              <span
                className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[11px] font-medium"
                style={{ color: 'var(--bad)', background: 'var(--bad-soft)' }}
              >
                <WifiOff className="w-3 h-3" />
                offline
              </span>
            ) : (
              <span
                className="inline-block w-1.5 h-1.5 rounded-full live-dot"
                style={{ background: 'var(--ok)' }}
                title={state ? `Live · updated ${formatTime(state.generatedAt)}` : 'Connecting'}
              />
            )}
          </div>

          {/* Nav tabs */}
          <nav className="flex items-center gap-1 p-0.5 rounded-lg" style={{ background: 'var(--bg)', border: '1px solid var(--border)' }}>
            {(
              [
                { id: 'runs', label: 'Runs', icon: Activity, badge: k && k.running > 0 ? { text: String(k.running), tone: 'accent' as const } : null },
                { id: 'providers', label: 'Providers', icon: Cpu, badge: coolingCount > 0 ? { text: `${coolingCount} cool`, tone: 'warn' as const } : null },
                { id: 'projects', label: 'Projects', icon: FolderKanban, badge: state && state.projects.length > 0 ? { text: String(state.projects.length), tone: 'muted' as const } : null },
              ] as const
            ).map(({ id, label, icon: Icon, badge }) => {
              const on = tab === id;
              return (
                <button
                  key={id}
                  type="button"
                  onClick={() => onTab(id)}
                  className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-md text-[12px] font-medium transition-colors cursor-pointer"
                  style={
                    on
                      ? { background: 'var(--surface)', color: 'var(--fg)', boxShadow: '0 1px 2px rgba(0,0,0,.08)' }
                      : { color: 'var(--fg-secondary)' }
                  }
                >
                  <Icon className="w-3.5 h-3.5" />
                  <span>{label}</span>
                  {badge && (
                    <span
                      className="px-1.5 py-0 rounded-full text-[10px] mono nums font-semibold"
                      style={
                        badge.tone === 'accent'
                          ? { color: 'var(--accent)', background: 'var(--accent-soft)' }
                          : badge.tone === 'warn'
                          ? { color: 'var(--warn)', background: 'var(--warn-soft)' }
                          : { color: 'var(--fg-muted)', background: 'var(--hover)' }
                      }
                    >
                      {badge.text}
                    </span>
                  )}
                </button>
              );
            })}
          </nav>
        </div>

        {/* Right controls */}
        <div className="flex items-center gap-2 shrink-0">
          <select
            aria-label="Filter by project"
            value={project}
            onChange={(e) => onProject(e.target.value)}
            className="h-7 px-2 rounded-md text-[12px] outline-none cursor-pointer max-w-[180px] truncate"
            style={{ background: 'var(--bg)', color: 'var(--fg)', border: '1px solid var(--border)' }}
          >
            <option value="">All projects</option>
            {(state?.projects ?? []).map((p) => (
              <option key={p} value={p}>{baseName(p)}</option>
            ))}
          </select>

          <div
            className="inline-flex items-center rounded-md p-0.5 text-[11px] mono"
            style={{ background: 'var(--bg)', border: '1px solid var(--border)' }}
          >
            {(['1', '2', '7', '14'] as const).map((d) => (
              <button
                key={d}
                type="button"
                onClick={() => onDays(d)}
                className="px-2 py-0.5 rounded cursor-pointer transition-colors"
                style={
                  days === d
                    ? { background: 'var(--surface)', color: 'var(--fg)', fontWeight: 600 }
                    : { color: 'var(--fg-muted)' }
                }
              >
                {d}d
              </button>
            ))}
          </div>

          <button
            type="button"
            onClick={onToggleTheme}
            title={dark ? 'Switch to light theme' : 'Switch to dark theme'}
            className="inline-flex items-center justify-center w-7 h-7 rounded-md cursor-pointer transition-colors"
            style={{ background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
          >
            {dark ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
          </button>
        </div>
      </header>

      {/* Compact KPI ribbon */}
      {k && (
        <div
          className="flex items-center gap-5 px-4 py-1.5 text-[12px] overflow-x-auto"
          style={{ background: 'var(--elevated)', borderTop: '1px solid var(--border)' }}
        >
          <div className="flex items-center gap-2 shrink-0">
            <span style={{ color: 'var(--fg-muted)' }}>Active</span>
            <span className="font-semibold mono nums" style={{ color: k.running > 0 ? 'var(--accent)' : 'var(--fg)' }}>
              {k.running}
            </span>
            {k.waitingSeat > 0 && (
              <span
                className="px-1.5 py-0.2 rounded text-[11px] mono font-medium"
                style={{ color: 'var(--warn)', background: 'var(--warn-soft)' }}
              >
                {k.waitingSeat} seat wait
              </span>
            )}
          </div>

          <span style={{ color: 'var(--border-strong)' }}>|</span>

          <div className="flex items-center gap-1.5 shrink-0">
            <span style={{ color: 'var(--fg-muted)' }}>Today</span>
            <span className="font-semibold mono nums" style={{ color: 'var(--ok)' }}>{k.endedTodayOk} ok</span>
            <span style={{ color: 'var(--fg-muted)' }}>/</span>
            <span className="font-semibold mono nums" style={{ color: k.endedTodayNotOk > 0 ? 'var(--bad)' : 'var(--fg-muted)' }}>
              {k.endedTodayNotOk} fail
            </span>
          </div>

          <span style={{ color: 'var(--border-strong)' }}>|</span>

          <div className="flex items-center gap-2 shrink-0">
            <span style={{ color: 'var(--fg-muted)' }}>Spend</span>
            <span className="font-semibold mono nums">{usd(k.costToday)}</span>
            <span style={{ color: 'var(--fg-muted)' }} className="mono nums">
              ({usd(k.costWindow)} / {state?.days}d)
            </span>
          </div>

          <span style={{ color: 'var(--border-strong)' }}>|</span>

          <div className="flex items-center gap-2 shrink-0">
            <span style={{ color: 'var(--fg-muted)' }}>Cache hit</span>
            <span className="font-semibold mono nums">{pct(k.cacheHit)}</span>
            {k.cacheHit != null && (
              <span className="inline-block w-14 h-1.5 rounded-full overflow-hidden" style={{ background: 'var(--border)' }}>
                <span
                  className="block h-full rounded-full"
                  style={{ width: `${Math.round(k.cacheHit * 100)}%`, background: 'var(--ok)' }}
                />
              </span>
            )}
          </div>

          <div className="ml-auto text-[11px] mono shrink-0 hidden lg:block" style={{ color: 'var(--fg-muted)' }}>
            {state.home} · {formatTime(state.generatedAt)}
          </div>
        </div>
      )}

      {/* Problems banner */}
      {state && state.problems.length > 0 && (
        <div
          className="flex items-center gap-2 px-4 py-1.5 text-[12px]"
          style={{ background: 'var(--bad-soft)', color: 'var(--bad)', borderTop: '1px solid var(--border)' }}
        >
          <AlertTriangle className="w-3.5 h-3.5 shrink-0" />
          <span className="truncate">{state.problems.join(' · ')}</span>
        </div>
      )}
    </div>
  );
}
