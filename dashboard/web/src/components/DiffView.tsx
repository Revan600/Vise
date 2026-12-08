import { useMemo, useState } from 'react';
import { ChevronDown, ChevronRight, FileCode2, Search, X } from 'lucide-react';
import { kTok } from '../format';

export interface ParsedFileDiff {
  path: string;
  added: number;
  removed: number;
  lines: string[];
}

export function parseUnifiedDiff(text: string): ParsedFileDiff[] {
  const rawLines = text.split('\n');
  const files: ParsedFileDiff[] = [];
  let cur: ParsedFileDiff | null = null;

  const push = () => {
    if (cur) files.push(cur);
  };

  for (const line of rawLines) {
    if (line.startsWith('diff --git ')) {
      push();
      const m = /^diff --git a\/(.+?) b\/(.+)$/.exec(line);
      cur = { path: m ? m[2] : line.slice(11), added: 0, removed: 0, lines: [line] };
      continue;
    }
    if (!cur && (line.startsWith('--- ') || line.startsWith('+++ '))) {
      cur = { path: line.slice(4).replace(/^[ab]\//, ''), added: 0, removed: 0, lines: [line] };
      continue;
    }
    if (!cur) {
      if (line.trim().length === 0) continue;
      cur = { path: 'diff', added: 0, removed: 0, lines: [] };
    }
    if (line.startsWith('+++ ') && cur.lines.length <= 4) {
      const p = line.slice(4).replace(/^b\//, '');
      if (p && p !== '/dev/null') cur.path = p;
    }
    if (line.startsWith('+') && !line.startsWith('+++')) cur.added++;
    else if (line.startsWith('-') && !line.startsWith('---')) cur.removed++;
    cur.lines.push(line);
  }
  push();
  return files;
}

interface DiffViewProps {
  diff: { text: string; bytes: number; truncated: boolean };
}

export function DiffView({ diff }: DiffViewProps) {
  const files = useMemo(() => parseUnifiedDiff(diff.text), [diff.text]);
  const [filter, setFilter] = useState('');
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({});

  const visible = useMemo(() => {
    const q = filter.trim().toLowerCase();
    return q ? files.filter((f) => f.path.toLowerCase().includes(q)) : files;
  }, [files, filter]);

  const totalAdded = useMemo(() => files.reduce((s, f) => s + f.added, 0), [files]);
  const totalRemoved = useMemo(() => files.reduce((s, f) => s + f.removed, 0), [files]);

  const toggle = (p: string) => setCollapsed((prev) => ({ ...prev, [p]: !prev[p] }));

  return (
    <div className="space-y-3">
      {/* Header summary & file jump bar */}
      <div
        className="rounded-lg p-3 space-y-2.5"
        style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
      >
        <div className="flex items-center justify-between gap-2 flex-wrap">
          <div className="flex items-center gap-3 text-[12px]">
            <span className="font-semibold">{files.length} file{files.length === 1 ? '' : 's'} changed</span>
            <span className="mono nums font-medium" style={{ color: 'var(--ok)' }}>+{totalAdded}</span>
            <span className="mono nums font-medium" style={{ color: 'var(--bad)' }}>-{totalRemoved}</span>
            {diff.truncated && (
              <span className="text-[11px] mono px-1.5 py-0.5 rounded" style={{ background: 'var(--warn-soft)', color: 'var(--warn)' }}>
                truncated: first {kTok(diff.text.length)} of {kTok(diff.bytes)} bytes
              </span>
            )}
          </div>

          <div className="flex items-center gap-2">
            <div className="relative">
              <Search className="w-3.5 h-3.5 absolute left-2 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: 'var(--fg-muted)' }} />
              <input
                type="text"
                value={filter}
                onChange={(e) => setFilter(e.target.value)}
                placeholder="Filter files…"
                className="h-7 pl-7 pr-6 rounded-md text-[11px] outline-none w-44"
                style={{ background: 'var(--bg)', color: 'var(--fg)', border: '1px solid var(--border)' }}
              />
              {filter && (
                <button
                  type="button"
                  onClick={() => setFilter('')}
                  className="absolute right-1.5 top-1/2 -translate-y-1/2 cursor-pointer"
                  style={{ color: 'var(--fg-muted)' }}
                >
                  <X className="w-3 h-3" />
                </button>
              )}
            </div>
            <button
              type="button"
              onClick={() => {
                const allClosed = visible.every((f) => collapsed[f.path]);
                const next: Record<string, boolean> = {};
                if (!allClosed) for (const f of visible) next[f.path] = true;
                setCollapsed(next);
              }}
              className="h-7 px-2 rounded-md text-[11px] cursor-pointer"
              style={{ background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
            >
              {visible.every((f) => collapsed[f.path]) ? 'Expand all' : 'Collapse all'}
            </button>
          </div>
        </div>

        {/* File chips */}
        {visible.length > 1 && (
          <div className="flex flex-wrap gap-1.5 max-h-28 overflow-y-auto pt-1">
            {visible.map((f, i) => (
              <a
                key={`${f.path}-${i}`}
                href={`#diff-file-${i}`}
                onClick={(e) => {
                  e.preventDefault();
                  setCollapsed((prev) => ({ ...prev, [f.path]: false }));
                  document.getElementById(`diff-file-${i}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
                }}
                className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded text-[11px] mono no-underline hover:opacity-85"
                style={{ background: 'var(--elevated)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
              >
                <span className="truncate max-w-[260px]">{f.path}</span>
                <span style={{ color: 'var(--ok)' }}>+{f.added}</span>
                <span style={{ color: 'var(--bad)' }}>-{f.removed}</span>
              </a>
            ))}
          </div>
        )}
      </div>

      {/* File diffs */}
      <div className="space-y-3">
        {visible.map((f, i) => {
          const isCollapsed = Boolean(collapsed[f.path]);
          return (
            <div
              key={`${f.path}-${i}`}
              id={`diff-file-${i}`}
              className="rounded-lg overflow-hidden"
              style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
            >
              <button
                type="button"
                onClick={() => toggle(f.path)}
                className="w-full flex items-center justify-between gap-2 px-3 py-2 text-left cursor-pointer"
                style={{ background: 'var(--elevated)', borderBottom: isCollapsed ? 'none' : '1px solid var(--border)' }}
              >
                <div className="flex items-center gap-2 min-w-0">
                  {isCollapsed ? <ChevronRight className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} /> : <ChevronDown className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} />}
                  <FileCode2 className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} />
                  <span className="mono text-[12px] font-medium truncate">{f.path}</span>
                </div>
                <div className="flex items-center gap-2 text-[11px] mono nums shrink-0">
                  <span style={{ color: 'var(--ok)' }}>+{f.added}</span>
                  <span style={{ color: 'var(--bad)' }}>-{f.removed}</span>
                </div>
              </button>

              {!isCollapsed && (
                <div className="overflow-x-auto" style={{ background: 'var(--code-bg)' }}>
                  <pre className="m-0 py-1.5 text-[12px] mono leading-[1.5]">
                    {f.lines.map((line, li) => {
                      const isMeta = line.startsWith('diff ') || line.startsWith('index ') || line.startsWith('---') || line.startsWith('+++');
                      const isHunk = line.startsWith('@@');
                      const isAdd = !isMeta && line.startsWith('+');
                      const isDel = !isMeta && line.startsWith('-');
                      const style = isAdd
                        ? { background: 'var(--diff-add-bg)', color: 'var(--diff-add-fg)' }
                        : isDel
                        ? { background: 'var(--diff-del-bg)', color: 'var(--diff-del-fg)' }
                        : isHunk
                        ? { background: 'var(--diff-hunk-bg)', color: 'var(--diff-hunk-fg)' }
                        : isMeta
                        ? { color: 'var(--fg-muted)' }
                        : { color: 'var(--fg)' };
                      return (
                        <span key={li} className="block px-3" style={style}>
                          {line || ' '}
                        </span>
                      );
                    })}
                  </pre>
                </div>
              )}
            </div>
          );
        })}
      </div>
    </div>
  );
}
