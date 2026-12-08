import { useEffect, useMemo, useState } from 'react';
import {
  AlertTriangle, ArrowLeft, Check, ChevronDown, ChevronRight, Copy,
  FileDiff, GitPullRequest, Layers, ListTree, MessageSquareText,
} from 'lucide-react';
import { baseName, cacheRatio, dur, formatTime, kTok, pct, usd, zoneLabel } from '../format';
import type { CompactionEvent, RunCard, RunRow } from '../types';
import { ContextChart } from './ContextChart';
import { DiffView, parseUnifiedDiff } from './DiffView';
import { ModePill, StatusDot, StatusPill } from './StatusBadge';
import { TimelineGatesView } from './TimelineGatesView';
import { TranscriptView } from './TranscriptView';

export type DetailTab = 'overview' | 'transcript' | 'diff' | 'timeline';

interface RunInspectorProps {
  card: RunCard | null;
  loading: boolean;
  error: string | null;
  row: RunRow | null;
  parentRow: RunRow | null;
  onSelectJournal: (journal: string) => void;
  onBackMobile?: () => void;
}

function CompactionCard({ item }: { item: CompactionEvent }) {
  const [showNotes, setShowNotes] = useState(false);
  const [showState, setShowState] = useState(false);
  return (
    <div
      className="rounded-lg p-3 space-y-2 text-[12px]"
      style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
    >
      <div className="flex items-center justify-between gap-2 flex-wrap">
        <div className="flex items-center gap-2 mono">
          <span className="px-1.5 py-0.5 rounded text-[11px] font-semibold" style={{ background: 'var(--ok-soft)', color: 'var(--ok)' }}>
            step {item.step}
          </span>
          <span>{kTok(item.promptTokens)} → ~{kTok(item.tokensAfter)} tok</span>
          <span style={{ color: 'var(--fg-muted)' }}>· {item.tailTurns} tail · {usd(item.costUsd)}</span>
        </div>
        <span className="mono text-[11px]" style={{ color: 'var(--fg-muted)' }}>{formatTime(item.ts)}</span>
      </div>

      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={() => setShowNotes((v) => !v)}
          className="inline-flex items-center gap-1 px-2 py-0.5 rounded text-[11px] cursor-pointer"
          style={{ background: 'var(--elevated)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
        >
          {showNotes ? <ChevronDown className="w-3 h-3" /> : <ChevronRight className="w-3 h-3" />}
          Notes ({item.notesWords} words{item.notesFrom !== 'text' ? `, ${item.notesFrom}` : ''})
        </button>
        <button
          type="button"
          onClick={() => setShowState((v) => !v)}
          className="inline-flex items-center gap-1 px-2 py-0.5 rounded text-[11px] cursor-pointer"
          style={{ background: 'var(--elevated)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
        >
          {showState ? <ChevronDown className="w-3 h-3" /> : <ChevronRight className="w-3 h-3" />}
          State block
        </button>
      </div>

      {showNotes && (
        <pre className="m-0 p-2.5 rounded-md text-[11px] mono whitespace-pre-wrap break-words max-h-72 overflow-y-auto" style={{ background: 'var(--code-bg)', border: '1px solid var(--border)' }}>
          {item.notes}
        </pre>
      )}
      {showState && (
        <pre className="m-0 p-2.5 rounded-md text-[11px] mono whitespace-pre-wrap break-words max-h-72 overflow-y-auto" style={{ background: 'var(--code-bg)', border: '1px solid var(--border)' }}>
          {item.state}
        </pre>
      )}
    </div>
  );
}

export function RunInspector({ card, loading, error, row, parentRow, onSelectJournal, onBackMobile }: RunInspectorProps) {
  const [tab, setTab] = useState<DetailTab>('overview');
  const [highlightStep, setHighlightStep] = useState<number | null>(null);
  const [copied, setCopied] = useState(false);

  const diffFileCount = useMemo(() => (card?.diff ? parseUnifiedDiff(card.diff.text).length : 0), [card?.diff]);

  // If the current tab has no content on the newly selected run, fall back gracefully to overview.
  useEffect(() => {
    setHighlightStep(null);
    if (!card) return;
    if (tab === 'transcript' && !card.transcript) setTab('overview');
    if (tab === 'diff' && !card.diff) setTab('overview');
  }, [card?.journal]);

  if (error) {
    return (
      <div className="flex-1 flex items-center justify-center p-8">
        <div className="rounded-lg p-4 max-w-md text-[12px]" style={{ background: 'var(--bad-soft)', color: 'var(--bad)', border: '1px solid var(--bad)' }}>
          {error}
        </div>
      </div>
    );
  }

  if (!card) {
    return (
      <div className="flex-1 flex items-center justify-center p-8 text-[13px]" style={{ color: 'var(--fg-muted)' }}>
        {loading ? 'Loading run…' : 'Select a run on the left to inspect its timeline, diff, and transcript.'}
      </div>
    );
  }

  const s = card.summary;
  const title = row ? zoneLabel(row) : s.zone || card.zone;
  const ctxNow = s.prompts.length > 0 ? s.prompts[s.prompts.length - 1] : null;
  const ctxPeak = s.prompts.length > 0 ? Math.max(...s.prompts) : null;
  const hit = cacheRatio(s.tokens);

  const copyPath = () => {
    navigator.clipboard?.writeText(card.journal).then(() => {
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    }).catch(() => {});
  };

  return (
    <section className="flex-1 flex flex-col h-full min-w-0 overflow-hidden" style={{ background: 'var(--bg)' }}>
      {/* Sticky run header */}
      <div className="shrink-0 px-5 pt-3.5 pb-0" style={{ background: 'var(--surface)', borderBottom: '1px solid var(--border)' }}>
        {/* Breadcrumb / mobile back */}
        <div className="flex items-center gap-2 mb-1.5 flex-wrap">
          {onBackMobile && (
            <button
              type="button"
              onClick={onBackMobile}
              className="md:hidden inline-flex items-center gap-1 text-[11px] font-medium cursor-pointer"
              style={{ color: 'var(--accent)' }}
            >
              <ArrowLeft className="w-3.5 h-3.5" />
              All runs
            </button>
          )}
          {parentRow && (
            <button
              type="button"
              onClick={() => onSelectJournal(parentRow.journal)}
              className="inline-flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-medium cursor-pointer"
              style={{ background: 'var(--elevated)', color: 'var(--accent)', border: '1px solid var(--border)' }}
            >
              <ArrowLeft className="w-3 h-3" />
              Parent run: {zoneLabel(parentRow)}
            </button>
          )}
        </div>

        {/* Title row */}
        <div className="flex items-start justify-between gap-3 flex-wrap">
          <div className="min-w-0">
            <div className="flex items-center gap-2 flex-wrap">
              <h2 className="text-[16px] font-semibold tracking-tight m-0 truncate">{title}</h2>
              <StatusPill status={card.running ? 'running' : card.status} label={card.status} />
              <ModePill mode={s.mode} review={row?.reviewRun} />
              {loading && (
                <span className="text-[11px] mono" style={{ color: 'var(--fg-muted)' }}>syncing…</span>
              )}
            </div>

            <div className="flex items-center gap-2 mt-1 text-[12px] flex-wrap" style={{ color: 'var(--fg-secondary)' }}>
              {row?.project && <span className="font-medium" title={row.project}>{baseName(row.project)}</span>}
              {row?.project && <span style={{ color: 'var(--fg-muted)' }}>·</span>}
              <span className="mono">{card.providerPath || s.provider || '—'}</span>
              {s.model && <span className="mono" style={{ color: 'var(--fg-muted)' }}>/ {s.model}</span>}
              {s.servedBy && s.servedBy !== s.provider && (
                <span className="mono text-[11px]" style={{ color: 'var(--fg-muted)' }}>via {s.servedBy}</span>
              )}
              {row?.pid && (
                <>
                  <span style={{ color: 'var(--fg-muted)' }}>·</span>
                  <span className="mono text-[11px]" style={{ color: 'var(--fg-muted)' }}>pid {row.pid}</span>
                </>
              )}
            </div>
          </div>

          <button
            type="button"
            onClick={copyPath}
            title={card.journal}
            className="inline-flex items-center gap-1.5 h-7 px-2.5 rounded-md text-[11px] mono cursor-pointer shrink-0"
            style={{ background: 'var(--bg)', color: 'var(--fg-secondary)', border: '1px solid var(--border)' }}
          >
            {copied ? <Check className="w-3 h-3" style={{ color: 'var(--ok)' }} /> : <Copy className="w-3 h-3" />}
            {copied ? 'Copied' : 'Journal path'}
          </button>
        </div>

        {/* Compact stat strip */}
        <div className="grid grid-cols-2 sm:grid-cols-5 gap-2 mt-3">
          {[
            { label: 'Steps', value: String(s.steps), sub: s.firstEditStep != null ? `1st edit st ${s.firstEditStep}` : undefined },
            { label: 'Cost', value: usd(s.costUsd), sub: s.end?.wallMs ? dur(s.end.wallMs) : row?.wallMs ? dur(row.wallMs) : undefined },
            {
              label: 'Context',
              value: ctxNow != null ? kTok(ctxNow) : '—',
              sub: ctxPeak != null && ctxPeak > (ctxNow ?? 0) ? `peak ${kTok(ctxPeak)}` : undefined,
            },
            {
              label: 'Tokens in / out',
              value: `${kTok(s.tokens.input)} / ${kTok(s.tokens.output)}`,
              sub: `cache ${kTok(s.tokens.cacheRead)}`,
            },
            { label: 'Cache hit', value: pct(hit), sub: card.trims.length || card.compactions.length ? `${card.trims.length}T · ${card.compactions.length}C` : undefined },
          ].map((m) => (
            <div
              key={m.label}
              className="rounded-md px-2.5 py-1.5"
              style={{ background: 'var(--elevated)', border: '1px solid var(--border)' }}
            >
              <div className="text-[10px] uppercase tracking-wider" style={{ color: 'var(--fg-muted)' }}>{m.label}</div>
              <div className="text-[13px] font-semibold mono nums leading-snug">{m.value}</div>
              {m.sub && <div className="text-[10px] mono truncate" style={{ color: 'var(--fg-muted)' }}>{m.sub}</div>}
            </div>
          ))}
        </div>

        {/* Inner tabs */}
        <div className="flex items-center gap-1 mt-3 -mb-px overflow-x-auto">
          {(
            [
              { id: 'overview', label: 'Overview', icon: Layers, count: null, disabled: false },
              { id: 'transcript', label: 'Transcript', icon: MessageSquareText, count: card.transcript ? card.transcript.messages.length + card.transcript.skipped : 0, disabled: !card.transcript },
              { id: 'diff', label: 'Diff', icon: FileDiff, count: diffFileCount, disabled: !card.diff },
              { id: 'timeline', label: 'Timeline & Gates', icon: ListTree, count: card.timeline.length + card.gates.length, disabled: false },
            ] as const
          ).map(({ id, label, icon: Icon, count, disabled }) => {
            const on = tab === id;
            return (
              <button
                key={id}
                type="button"
                disabled={disabled}
                onClick={() => setTab(id)}
                className="inline-flex items-center gap-1.5 px-3 py-2 text-[12px] font-medium border-b-2 transition-colors whitespace-nowrap"
                style={{
                  borderColor: on ? 'var(--accent)' : 'transparent',
                  color: disabled ? 'var(--fg-muted)' : on ? 'var(--fg)' : 'var(--fg-secondary)',
                  opacity: disabled ? 0.45 : 1,
                  cursor: disabled ? 'not-allowed' : 'pointer',
                }}
              >
                <Icon className="w-3.5 h-3.5" />
                <span>{label}</span>
                {count != null && count > 0 && (
                  <span className="px-1.5 py-0 rounded-full text-[10px] mono nums" style={{ background: 'var(--hover)', color: 'var(--fg-secondary)' }}>
                    {count}
                  </span>
                )}
              </button>
            );
          })}
        </div>
      </div>

      {/* Tab body */}
      <div className="flex-1 overflow-y-auto p-5">
        {s.unsupported && (
          <div className="mb-4 px-3 py-2 rounded-lg text-[12px]" style={{ background: 'var(--warn-soft)', color: 'var(--warn)', border: '1px solid var(--warn)' }}>
            Unsupported format: {s.unsupported}
          </div>
        )}

        {tab === 'overview' && (
          <div className="space-y-5 max-w-5xl">
            <ContextChart
              card={card}
              onSelectStep={(step) => {
                setHighlightStep(step);
                setTab('timeline');
              }}
            />

            {/* Warnings */}
            {card.warnings.length > 0 && (
              <section className="space-y-2">
                <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--warn)' }}>
                  Warnings ({card.warnings.length})
                </h3>
                <div className="rounded-lg overflow-hidden" style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}>
                  {card.warnings.map((w, i) => (
                    <div
                      key={i}
                      className="flex items-start gap-2 px-3 py-2 text-[12px]"
                      style={{ borderBottom: i === card.warnings.length - 1 ? 'none' : '1px solid var(--border)' }}
                    >
                      <AlertTriangle className="w-3.5 h-3.5 mt-0.5 shrink-0" style={{ color: 'var(--warn)' }} />
                      <span className="mono text-[11px] shrink-0" style={{ color: 'var(--fg-muted)' }}>{formatTime(w.ts)}</span>
                      <span className="break-words">{w.text}</span>
                    </div>
                  ))}
                </div>
              </section>
            )}

            {/* Review rounds */}
            {card.reviews.length > 0 && (
              <section className="space-y-2">
                <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
                  Review rounds ({card.reviews.length})
                </h3>
                <div className="grid gap-2">
                  {card.reviews.map((r) => (
                    <button
                      key={r.journal}
                      type="button"
                      onClick={() => onSelectJournal(r.journal)}
                      className="w-full text-left rounded-lg px-3.5 py-2.5 flex items-center justify-between gap-3 cursor-pointer transition-colors"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
                    >
                      <div className="flex items-center gap-2.5 min-w-0">
                        <GitPullRequest className="w-4 h-4 shrink-0" style={{ color: 'var(--review)' }} />
                        <StatusDot status={r.status ? 'ended' : 'running'} endStatus={r.status} />
                        <span className="font-semibold mono text-[12px]">round {r.round}</span>
                        {r.provider && <span className="mono text-[11px]" style={{ color: 'var(--fg-secondary)' }}>{r.provider}</span>}
                        {r.verdict && <span className="text-[12px] truncate" style={{ color: 'var(--fg-muted)' }}>— {r.verdict}</span>}
                      </div>
                      <div className="flex items-center gap-3 text-[11px] mono nums shrink-0" style={{ color: 'var(--fg-secondary)' }}>
                        <span>{r.steps} st</span>
                        <span>{usd(r.costUsd)}</span>
                        <StatusPill status={r.status ? 'ended' : 'running'} endStatus={r.status} label={r.status || 'running'} />
                      </div>
                    </button>
                  ))}
                </div>
              </section>
            )}

            {/* Compactions */}
            {card.compactions.length > 0 && (
              <section className="space-y-2">
                <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
                  Compactions ({card.compactions.length})
                </h3>
                <div className="space-y-2">
                  {card.compactions.map((c, i) => <CompactionCard key={i} item={c} />)}
                </div>
              </section>
            )}

            {/* Final report */}
            {card.report != null && (
              <section className="space-y-2">
                <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
                  Final report
                </h3>
                <pre
                  className="m-0 p-3.5 rounded-lg text-[12px] mono whitespace-pre-wrap break-words leading-relaxed max-h-[520px] overflow-y-auto"
                  style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
                >
                  {card.report}
                </pre>
              </section>
            )}
          </div>
        )}

        {tab === 'transcript' && card.transcript && (
          <div className="max-w-5xl">
            <TranscriptView transcript={card.transcript} running={card.running} />
          </div>
        )}

        {tab === 'diff' && card.diff && (
          <div className="max-w-6xl">
            <DiffView diff={card.diff} />
          </div>
        )}

        {tab === 'timeline' && (
          <div className="max-w-5xl">
            <TimelineGatesView gates={card.gates} timeline={card.timeline} highlightStep={highlightStep} />
          </div>
        )}
      </div>
    </section>
  );
}
