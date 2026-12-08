import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowDownToLine, Brain, ChevronDown, ChevronRight, Search, Terminal, Wrench, X } from 'lucide-react';
import { kTok, summarizeToolInput } from '../format';
import type { Transcript, TranscriptBlock } from '../types';

type FilterMode = 'all' | 'text' | 'tools';

interface TranscriptViewProps {
  transcript: Transcript;
  running: boolean;
}

function ToolCallRow({ block }: { block: TranscriptBlock }) {
  const [open, setOpen] = useState(false);
  const preview = summarizeToolInput(block.input);
  let pretty = block.input ?? '';
  if (open && block.input) {
    try {
      pretty = JSON.stringify(JSON.parse(block.input), null, 2);
    } catch {
      pretty = block.input;
    }
  }
  return (
    <div
      className="rounded-md overflow-hidden"
      style={{ background: 'var(--elevated)', border: '1px solid var(--border)' }}
    >
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        className="w-full flex items-center gap-2 px-2.5 py-1.5 text-left text-[12px] cursor-pointer hover:opacity-90"
      >
        {open ? <ChevronDown className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} /> : <ChevronRight className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} />}
        <Wrench className="w-3 h-3 shrink-0" style={{ color: 'var(--accent)' }} />
        <span className="font-semibold mono text-[11px] shrink-0" style={{ color: 'var(--accent)' }}>{block.name}</span>
        <span className="mono text-[11px] truncate" style={{ color: 'var(--fg-secondary)' }}>{preview}</span>
      </button>
      {open && (
        <pre
          className="m-0 p-2.5 text-[11px] mono overflow-x-auto max-h-[320px] overflow-y-auto whitespace-pre-wrap break-words"
          style={{ background: 'var(--code-bg)', borderTop: '1px solid var(--border)', color: 'var(--fg)' }}
        >
          {pretty}
        </pre>
      )}
    </div>
  );
}

function ToolResultRow({ block, forceOpen }: { block: TranscriptBlock; forceOpen: boolean }) {
  const [open, setOpen] = useState(Boolean(block.error));
  const isOpen = forceOpen || open;
  const firstLine = (block.text ?? '').split('\n').find((l) => l.trim().length > 0)?.slice(0, 120) ?? '(empty)';
  return (
    <div
      className="rounded-md overflow-hidden"
      style={{
        background: 'var(--elevated)',
        border: `1px solid ${block.error ? 'var(--bad)' : 'var(--border)'}`,
      }}
    >
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        className="w-full flex items-center gap-2 px-2.5 py-1.5 text-left text-[12px] cursor-pointer"
      >
        {isOpen ? <ChevronDown className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} /> : <ChevronRight className="w-3.5 h-3.5 shrink-0" style={{ color: 'var(--fg-muted)' }} />}
        <Terminal className="w-3 h-3 shrink-0" style={{ color: block.error ? 'var(--bad)' : 'var(--fg-muted)' }} />
        <span
          className="mono text-[11px] font-medium shrink-0"
          style={{ color: block.error ? 'var(--bad)' : 'var(--fg-secondary)' }}
        >
          {block.error ? 'error' : 'result'}
        </span>
        <span className="mono text-[10px] shrink-0 px-1.5 py-0 rounded" style={{ background: 'var(--hover)', color: 'var(--fg-muted)' }}>
          {kTok(block.chars || (block.text?.length ?? 0))} ch
        </span>
        <span className="mono text-[11px] truncate" style={{ color: 'var(--fg-muted)' }}>{firstLine}</span>
      </button>
      {isOpen && (
        <div style={{ borderTop: '1px solid var(--border)', background: 'var(--code-bg)' }}>
          <pre className="m-0 p-2.5 text-[11px] mono overflow-x-auto max-h-[380px] overflow-y-auto whitespace-pre-wrap break-words">
            {block.text}
          </pre>
          {block.chars && block.text && (
            <div className="px-2.5 py-1 text-[10px] mono" style={{ color: 'var(--fg-muted)', borderTop: '1px solid var(--border)' }}>
              Showing first {kTok(block.text.length)} of {kTok(block.chars)} chars
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function ThinkingRow({ block, defaultOpen }: { block: TranscriptBlock; defaultOpen: boolean }) {
  const [open, setOpen] = useState(defaultOpen);
  useEffect(() => {
    setOpen(defaultOpen);
  }, [defaultOpen]);

  return (
    <div
      className="rounded-md overflow-hidden"
      style={{ background: 'var(--elevated)', border: '1px solid var(--border)' }}
    >
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        className="w-full flex items-center gap-2 px-2.5 py-1.5 text-left text-[11px] cursor-pointer"
        style={{ color: 'var(--fg-muted)' }}
      >
        {open ? <ChevronDown className="w-3.5 h-3.5 shrink-0" /> : <ChevronRight className="w-3.5 h-3.5 shrink-0" />}
        <Brain className="w-3 h-3 shrink-0" />
        <span className="font-medium">reasoning</span>
        <span className="mono text-[10px]">{kTok(block.chars || (block.text?.length ?? 0))} chars</span>
      </button>
      {open && (
        <pre
          className="m-0 p-2.5 text-[11px] mono overflow-x-auto max-h-[360px] overflow-y-auto whitespace-pre-wrap break-words"
          style={{ background: 'var(--code-bg)', borderTop: '1px solid var(--border)', color: 'var(--fg-secondary)' }}
        >
          {block.text}
        </pre>
      )}
    </div>
  );
}

export function TranscriptView({ transcript, running }: TranscriptViewProps) {
  const [mode, setMode] = useState<FilterMode>('all');
  const [showReasoning, setShowReasoning] = useState(false);
  const [expandResults, setExpandResults] = useState(false);
  const [search, setSearch] = useState('');
  const [follow, setFollow] = useState(running);
  const bottomRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (follow && running) {
      bottomRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
    }
  }, [transcript.messages.length, follow, running]);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return transcript.messages
      .map((m, idx) => {
        const blocks = m.blocks.filter((b) => {
          if (mode === 'text' && b.type !== 'text' && !(b.type === 'tool_result' && b.error)) return false;
          if (mode === 'tools' && b.type !== 'tool_use' && b.type !== 'tool_result') return false;
          if (!q) return true;
          const hay = [b.name, b.input, b.text].filter(Boolean).join(' ').toLowerCase();
          return hay.includes(q);
        });
        return { idx, role: m.role, blocks };
      })
      .filter((m) => m.blocks.length > 0);
  }, [transcript.messages, mode, search]);

  return (
    <div className="space-y-3">
      {/* Toolbar */}
      <div
        className="sticky top-0 z-10 flex items-center justify-between gap-2 flex-wrap p-2 rounded-lg"
        style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
      >
        <div className="flex items-center gap-1.5 flex-wrap">
          <div className="inline-flex rounded-md p-0.5 text-[11px]" style={{ background: 'var(--bg)', border: '1px solid var(--border)' }}>
            {(
              [
                { id: 'all', label: 'All' },
                { id: 'text', label: 'Text & Errors' },
                { id: 'tools', label: 'Tools' },
              ] as const
            ).map((t) => (
              <button
                key={t.id}
                type="button"
                onClick={() => setMode(t.id)}
                className="px-2 py-0.5 rounded cursor-pointer font-medium"
                style={mode === t.id ? { background: 'var(--surface)', color: 'var(--fg)' } : { color: 'var(--fg-muted)' }}
              >
                {t.label}
              </button>
            ))}
          </div>

          <button
            type="button"
            onClick={() => setShowReasoning((v) => !v)}
            className="inline-flex items-center gap-1 px-2 py-1 rounded-md text-[11px] font-medium cursor-pointer"
            style={
              showReasoning
                ? { background: 'var(--accent-soft)', color: 'var(--accent)' }
                : { background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }
            }
          >
            <Brain className="w-3 h-3" />
            Reasoning
          </button>

          <button
            type="button"
            onClick={() => setExpandResults((v) => !v)}
            className="px-2 py-1 rounded-md text-[11px] font-medium cursor-pointer"
            style={
              expandResults
                ? { background: 'var(--accent-soft)', color: 'var(--accent)' }
                : { background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }
            }
          >
            {expandResults ? 'Collapse results' : 'Expand results'}
          </button>

          {running && (
            <button
              type="button"
              onClick={() => setFollow((v) => !v)}
              className="inline-flex items-center gap-1 px-2 py-1 rounded-md text-[11px] font-medium cursor-pointer"
              style={
                follow
                  ? { background: 'var(--ok-soft)', color: 'var(--ok)' }
                  : { background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }
              }
            >
              <ArrowDownToLine className="w-3 h-3" />
              Follow live
            </button>
          )}
        </div>

        <div className="relative flex-1 min-w-[160px] max-w-[260px]">
          <Search className="w-3.5 h-3.5 absolute left-2 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: 'var(--fg-muted)' }} />
          <input
            type="text"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search transcript…"
            className="w-full h-7 pl-7 pr-6 rounded-md text-[11px] outline-none"
            style={{ background: 'var(--bg)', color: 'var(--fg)', border: '1px solid var(--border)' }}
          />
          {search && (
            <button
              type="button"
              onClick={() => setSearch('')}
              className="absolute right-1.5 top-1/2 -translate-y-1/2 cursor-pointer"
              style={{ color: 'var(--fg-muted)' }}
            >
              <X className="w-3 h-3" />
            </button>
          )}
        </div>
      </div>

      {transcript.skipped > 0 && (
        <div
          className="px-3 py-2 rounded-md text-[11px] mono"
          style={{ background: 'var(--elevated)', color: 'var(--fg-muted)', border: '1px solid var(--border)' }}
        >
          First {transcript.skipped} message(s) omitted from the start of a long conversation.
        </div>
      )}

      {filtered.length === 0 ? (
        <div className="p-8 text-center text-[12px]" style={{ color: 'var(--fg-muted)' }}>
          No messages match the current filter.
        </div>
      ) : (
        <div className="space-y-3">
          {filtered.map((m) => {
            const isCompaction = m.role === 'compaction';
            const isAssistant = m.role === 'assistant';
            const borderColor = isCompaction ? 'var(--ok)' : isAssistant ? 'var(--accent)' : 'var(--border-strong)';
            return (
              <div
                key={m.idx}
                className="rounded-lg p-3 space-y-2"
                style={{
                  background: isCompaction ? 'var(--ok-soft)' : 'var(--surface)',
                  border: '1px solid var(--border)',
                  borderLeft: `3px solid ${borderColor}`,
                }}
              >
                <div className="flex items-center justify-between text-[10px] mono uppercase tracking-wider" style={{ color: 'var(--fg-muted)' }}>
                  <span style={{ color: isCompaction ? 'var(--ok)' : isAssistant ? 'var(--accent)' : 'var(--fg-secondary)', fontWeight: 600 }}>
                    {m.role}
                  </span>
                  <span>#{m.idx + 1 + transcript.skipped}</span>
                </div>

                {m.blocks.map((b, bi) => {
                  if (b.type === 'text') {
                    return (
                      <div key={bi}>
                        <pre
                          className="m-0 p-2.5 rounded-md text-[12px] mono whitespace-pre-wrap break-words leading-relaxed"
                          style={{ background: isCompaction ? 'transparent' : 'var(--code-bg)', color: 'var(--fg)' }}
                        >
                          {b.text}
                        </pre>
                        {b.chars && b.text && (
                          <div className="mt-1 text-[10px] mono" style={{ color: 'var(--fg-muted)' }}>
                            first {kTok(b.text.length)} of {kTok(b.chars)} chars
                          </div>
                        )}
                      </div>
                    );
                  }
                  if (b.type === 'thinking') {
                    return <ThinkingRow key={bi} block={b} defaultOpen={showReasoning} />;
                  }
                  if (b.type === 'tool_use') {
                    return <ToolCallRow key={bi} block={b} />;
                  }
                  if (b.type === 'tool_result') {
                    return <ToolResultRow key={bi} block={b} forceOpen={expandResults} />;
                  }
                  return null;
                })}
              </div>
            );
          })}
        </div>
      )}
      <div ref={bottomRef} />
    </div>
  );
}
