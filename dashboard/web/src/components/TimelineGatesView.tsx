import { useEffect, useState } from 'react';
import { CheckCircle2, ChevronDown, ChevronRight, XCircle } from 'lucide-react';
import { formatTime } from '../format';
import type { GateEvent, KeyEvent } from '../types';

interface TimelineGatesViewProps {
  gates: GateEvent[];
  timeline: KeyEvent[];
  highlightStep: number | null;
}

function GateCard({ gate }: { gate: GateEvent }) {
  const [open, setOpen] = useState(!gate.passed);
  return (
    <div
      className="rounded-lg overflow-hidden"
      style={{
        background: 'var(--surface)',
        border: `1px solid ${gate.passed ? 'var(--border)' : 'var(--bad)'}`,
      }}
    >
      <button
        type="button"
        onClick={() => gate.feedback && setOpen((v) => !v)}
        className={`w-full flex items-center justify-between gap-2 px-3 py-2 text-left ${gate.feedback ? 'cursor-pointer' : 'cursor-default'}`}
      >
        <div className="flex items-center gap-2 min-w-0">
          {gate.passed ? (
            <CheckCircle2 className="w-4 h-4 shrink-0" style={{ color: 'var(--ok)' }} />
          ) : (
            <XCircle className="w-4 h-4 shrink-0" style={{ color: 'var(--bad)' }} />
          )}
          <span className="font-semibold mono text-[12px]">{gate.gate}</span>
          <span
            className="px-1.5 py-0 rounded-full text-[10px] mono font-medium"
            style={gate.passed ? { color: 'var(--ok)', background: 'var(--ok-soft)' } : { color: 'var(--bad)', background: 'var(--bad-soft)' }}
          >
            {gate.passed ? 'passed' : 'failed'}
          </span>
          {gate.step > 0 && (
            <span className="text-[11px] mono" style={{ color: 'var(--fg-muted)' }}>step {gate.step}</span>
          )}
        </div>
        <div className="flex items-center gap-2 shrink-0 text-[11px] mono" style={{ color: 'var(--fg-muted)' }}>
          <span>{formatTime(gate.ts)}</span>
          {gate.feedback && (open ? <ChevronDown className="w-3.5 h-3.5" /> : <ChevronRight className="w-3.5 h-3.5" />)}
        </div>
      </button>
      {gate.feedback && open && (
        <pre
          className="m-0 p-3 text-[11px] mono whitespace-pre-wrap break-words max-h-[340px] overflow-y-auto"
          style={{ background: 'var(--code-bg)', borderTop: '1px solid var(--border)', color: 'var(--fg)' }}
        >
          {gate.feedback}
        </pre>
      )}
    </div>
  );
}

export function TimelineGatesView({ gates, timeline, highlightStep }: TimelineGatesViewProps) {
  useEffect(() => {
    if (highlightStep == null) return;
    const rows = Array.from(document.querySelectorAll<HTMLElement>('[data-timeline-step]'));
    const match = rows.find((el) => Number(el.dataset.timelineStep) >= highlightStep) ?? rows[rows.length - 1];
    match?.scrollIntoView({ behavior: 'smooth', block: 'center' });
  }, [highlightStep]);

  const kindColor = (kind: string) => {
    if (kind === 'gate failed' || kind === 'warning') return 'var(--bad)';
    if (kind === 'gate passed' || kind === 'compact') return 'var(--ok)';
    if (kind === 'trim' || kind === 'switch' || kind === 'seat wait') return 'var(--warn)';
    if (kind === 'tests' || kind === 'first edit') return 'var(--accent)';
    return 'var(--fg-secondary)';
  };

  return (
    <div className="space-y-5">
      {gates.length > 0 && (
        <section className="space-y-2">
          <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
            Gates ({gates.length})
          </h3>
          <div className="space-y-2">
            {gates.map((g, i) => <GateCard key={i} gate={g} />)}
          </div>
        </section>
      )}

      <section className="space-y-2">
        <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
          Timeline ({timeline.length})
        </h3>
        {timeline.length === 0 ? (
          <div className="p-4 rounded-lg text-[12px]" style={{ background: 'var(--surface)', border: '1px solid var(--border)', color: 'var(--fg-muted)' }}>
            No timeline events yet.
          </div>
        ) : (
          <div
            className="rounded-lg overflow-hidden"
            style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
          >
            {timeline.map((e, i) => {
              const hit = highlightStep != null && e.step === highlightStep;
              return (
                <div
                  key={i}
                  data-timeline-step={e.step || 0}
                  className="flex items-start gap-3 px-3 py-2 text-[12px]"
                  style={{
                    background: hit ? 'var(--active)' : 'transparent',
                    borderBottom: i === timeline.length - 1 ? 'none' : '1px solid var(--border)',
                  }}
                >
                  <span className="mono text-[11px] shrink-0 w-20" style={{ color: 'var(--fg-muted)' }}>
                    {formatTime(e.ts)}
                  </span>
                  <span className="mono text-[11px] shrink-0 w-14 text-right" style={{ color: 'var(--fg-muted)' }}>
                    {e.step ? `st ${e.step}` : ''}
                  </span>
                  <span className="mono text-[11px] font-semibold shrink-0 w-24" style={{ color: kindColor(e.kind) }}>
                    {e.kind}
                  </span>
                  <span className="min-w-0 break-words" style={{ color: 'var(--fg)' }}>{e.text}</span>
                </div>
              );
            })}
          </div>
        )}
      </section>
    </div>
  );
}
