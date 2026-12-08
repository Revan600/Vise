import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ProjectsView } from './components/ProjectsView';
import { ProvidersView } from './components/ProvidersView';
import { RunInspector } from './components/RunInspector';
import { RunList, type StatusFilter, groupRuns } from './components/RunList';
import { type NavTab, TopBar } from './components/TopBar';
import type { DashboardState, ProviderRow, RunCard } from './types';

function readInitialTheme(): boolean {
  try {
    const saved = localStorage.getItem('vise-theme');
    if (saved === 'dark') return true;
    if (saved === 'light') return false;
  } catch {
    // Ignore storage errors.
  }
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? true;
}

function readHash(): { tab: NavTab; days: string; project: string; run: string | null } {
  const p = new URLSearchParams(location.hash.slice(1));
  const rawTab = p.get('tab');
  const tab: NavTab = rawTab === 'providers' || rawTab === 'projects' ? rawTab : 'runs';
  const rawDays = p.get('days');
  const days = rawDays && ['1', '2', '7', '14'].includes(rawDays) ? rawDays : '2';
  return { tab, days, project: p.get('project') || '', run: p.get('run') || null };
}

export function App() {
  const initial = useMemo(readHash, []);
  const [dark, setDark] = useState(readInitialTheme);
  const [tab, setTab] = useState<NavTab>(initial.tab);
  const [days, setDays] = useState<string>(initial.days);
  const [project, setProject] = useState<string>(initial.project);
  const [selectedJournal, setSelectedJournal] = useState<string | null>(initial.run);
  const [mobileDetail, setMobileDetail] = useState<boolean>(Boolean(initial.run));

  const [state, setState] = useState<DashboardState | null>(null);
  const [providers, setProviders] = useState<ProviderRow[] | null>(null);
  const [disconnected, setDisconnected] = useState(false);

  const [card, setCard] = useState<RunCard | null>(null);
  const [cardLoading, setCardLoading] = useState(false);
  const [cardError, setCardError] = useState<string | null>(null);

  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState<StatusFilter>('all');
  const [providerFilter, setProviderFilter] = useState('');
  const searchRef = useRef<HTMLInputElement>(null);

  const cardSeq = useRef(0);
  const cardLastSeen = useRef<string | null>(null);
  const pollSeq = useRef(0);

  // Sync theme class to <html>
  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
    try {
      localStorage.setItem('vise-theme', dark ? 'dark' : 'light');
    } catch {
      // Ignore storage errors.
    }
  }, [dark]);

  // Sync URL hash
  useEffect(() => {
    const p = new URLSearchParams({ tab, days });
    if (project) p.set('project', project);
    if (selectedJournal) p.set('run', selectedJournal);
    const next = '#' + p.toString();
    if (location.hash !== next) history.replaceState(null, '', next);
  }, [tab, days, project, selectedJournal]);

  const loadCard = useCallback(async (journal: string, seenAt: string | null) => {
    const seq = ++cardSeq.current;
    setCardLoading(true);
    setCardError(null);
    try {
      const res = await fetch(`/api/run?journal=${encodeURIComponent(journal)}`, { cache: 'no-store' });
      const data = await res.json();
      if (seq !== cardSeq.current) return;
      if (!res.ok) {
        setCardError(data.error || `HTTP ${res.status}`);
        setCard(null);
      } else {
        setCard(data as RunCard);
        cardLastSeen.current = seenAt;
      }
    } catch (e) {
      if (seq !== cardSeq.current) return;
      setCardError(`Dashboard did not respond: ${String(e)}`);
    } finally {
      if (seq === cardSeq.current) setCardLoading(false);
    }
  }, []);

  // Load card when selectedJournal changes
  useEffect(() => {
    if (!selectedJournal) {
      setCard(null);
      setCardError(null);
      cardLastSeen.current = null;
      return;
    }
    const row = state?.runs.find((r) => r.journal === selectedJournal);
    loadCard(selectedJournal, row?.lastEventAt ?? null);
  }, [selectedJournal, loadCard]);

  // Poll /api/state (and /api/providers when on providers tab) every 2s
  const poll = useCallback(async () => {
    const seq = ++pollSeq.current;
    const params = new URLSearchParams({ days });
    if (project) params.set('project', project);
    const qs = params.toString();
    try {
      const stateRes = await fetch(`/api/state?${qs}`, { cache: 'no-store' });
      if (!stateRes.ok) throw new Error(String(stateRes.status));
      const nextState = (await stateRes.json()) as DashboardState;
      let nextProviders = providers;
      if (tab === 'providers') {
        const provRes = await fetch(`/api/providers?${qs}`, { cache: 'no-store' });
        if (provRes.ok) nextProviders = (await provRes.json()) as ProviderRow[];
      }
      if (seq !== pollSeq.current) return;
      setState(nextState);
      if (tab === 'providers') setProviders(nextProviders);
      setDisconnected(false);

      // Auto-select first active or newest run on initial load if none selected.
      setSelectedJournal((cur) => {
        if (cur) return cur;
        const live = nextState.runs.find((r) => r.status === 'running' && r.parent === null);
        const first = live ?? nextState.runs.find((r) => r.parent === null) ?? nextState.runs[0];
        return first?.journal ?? null;
      });
    } catch {
      if (seq === pollSeq.current) setDisconnected(true);
    }
  }, [days, project, tab]);

  useEffect(() => {
    poll();
    const id = setInterval(poll, 2000);
    return () => clearInterval(id);
  }, [poll]);

  // Refresh open card only when its lastEventAt advances
  useEffect(() => {
    if (!selectedJournal || !state) return;
    const row = state.runs.find((r) => r.journal === selectedJournal);
    if (row && row.lastEventAt !== cardLastSeen.current) {
      loadCard(selectedJournal, row.lastEventAt);
    }
  }, [state, selectedJournal, loadCard]);

  const selectedRow = useMemo(
    () => (selectedJournal && state ? state.runs.find((r) => r.journal === selectedJournal) ?? null : null),
    [state, selectedJournal],
  );

  const parentRow = useMemo(
    () => (selectedRow?.parent && state ? state.runs.find((r) => r.journal === selectedRow.parent) ?? null : null),
    [state, selectedRow],
  );

  // Ordered flat list of journals for j/k navigation
  const flatJournals = useMemo(() => {
    if (!state) return [];
    const groups = groupRuns(state.runs);
    const active = groups.filter((g) => g.row.status === 'running' || g.children.some((c) => c.status === 'running'));
    const recent = groups.filter((g) => g.row.status !== 'running' && !g.children.some((c) => c.status === 'running'));
    return [...active, ...recent].flatMap((g) => [g.row.journal, ...g.children.map((c) => c.journal)]);
  }, [state]);

  // Keyboard shortcuts
  useEffect(() => {
    const onKey = (ev: KeyboardEvent) => {
      const target = ev.target as HTMLElement | null;
      const inInput = target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT');
      if (ev.key === 'Escape') {
        if (inInput) (target as HTMLInputElement).blur();
        else if (mobileDetail) setMobileDetail(false);
        return;
      }
      if (inInput || ev.metaKey || ev.ctrlKey || ev.altKey) return;
      if (ev.key === '/') {
        ev.preventDefault();
        setTab('runs');
        setTimeout(() => searchRef.current?.focus(), 0);
      } else if (ev.key === '1') {
        setTab('runs');
      } else if (ev.key === '2') {
        setTab('providers');
      } else if (ev.key === '3') {
        setTab('projects');
      } else if (tab === 'runs' && (ev.key === 'j' || ev.key === 'ArrowDown' || ev.key === 'k' || ev.key === 'ArrowUp')) {
        if (flatJournals.length === 0) return;
        ev.preventDefault();
        const cur = selectedJournal ? flatJournals.indexOf(selectedJournal) : -1;
        const delta = ev.key === 'j' || ev.key === 'ArrowDown' ? 1 : -1;
        const nextIdx = cur < 0 ? 0 : Math.min(flatJournals.length - 1, Math.max(0, cur + delta));
        setSelectedJournal(flatJournals[nextIdx]);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [tab, flatJournals, selectedJournal, mobileDetail]);

  const selectRun = (journal: string) => {
    setSelectedJournal(journal);
    setMobileDetail(true);
  };

  return (
    <div className="h-full flex flex-col overflow-hidden">
      <TopBar
        tab={tab}
        onTab={setTab}
        state={state}
        days={days}
        onDays={setDays}
        project={project}
        onProject={setProject}
        dark={dark}
        onToggleTheme={() => setDark((d) => !d)}
        disconnected={disconnected}
      />

      {tab === 'runs' && (
        <main className="flex-1 flex min-h-0 overflow-hidden">
          <div className={`${mobileDetail ? 'hidden md:flex' : 'flex'} w-full md:w-auto h-full`}>
            <RunList
              runs={state?.runs ?? []}
              selectedJournal={selectedJournal}
              onSelect={selectRun}
              search={search}
              onSearch={setSearch}
              statusFilter={statusFilter}
              onStatusFilter={setStatusFilter}
              providerFilter={providerFilter}
              onProviderFilter={setProviderFilter}
              searchRef={searchRef}
            />
          </div>
          <div className={`${mobileDetail ? 'flex' : 'hidden md:flex'} flex-1 min-w-0 h-full`}>
            <RunInspector
              card={card}
              loading={cardLoading}
              error={cardError}
              row={selectedRow}
              parentRow={parentRow}
              onSelectJournal={selectRun}
              onBackMobile={() => setMobileDetail(false)}
            />
          </div>
        </main>
      )}

      {tab === 'providers' && (
        <ProvidersView
          providers={providers}
          seats={state?.seats ?? []}
          cooling={state?.cooling ?? []}
        />
      )}

      {tab === 'projects' && (
        <ProjectsView
          projects={state?.projectRows ?? []}
          onOpenProject={(root) => {
            setProject(root);
            setSelectedJournal(null);
            setTab('runs');
          }}
        />
      )}
    </div>
  );
}
