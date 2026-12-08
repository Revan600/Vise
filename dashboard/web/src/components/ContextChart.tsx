import { useEffect, useRef, useState } from 'react';
import { kTok, niceMax, usd } from '../format';
import type { RunCard } from '../types';

interface ContextChartProps {
  card: RunCard;
  onSelectStep: (step: number) => void;
}

export function ContextChart({ card, onSelectStep }: ContextChartProps) {
  const wrapRef = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(720);
  const [hoverIdx, setHoverIdx] = useState<number | null>(null);

  useEffect(() => {
    const el = wrapRef.current;
    if (!el) return;
    const ro = new ResizeObserver((entries) => {
      const w = entries[0]?.contentRect.width;
      if (w && w > 200) setWidth(Math.floor(w));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  const prompts = card.summary.prompts;
  const costs = card.costBySteps;
  const n = prompts.length;
  if (n === 0) return null;

  const H = 210;
  const L = 52;
  const R = 56;
  const T = 14;
  const B = 24;
  const w = Math.max(120, width - L - R);
  const h = H - T - B;

  const maxP = niceMax(Math.max(...prompts));
  const maxC = Math.max(0, ...costs);
  const topC = maxC > 0 ? niceMax(maxC) : 0;

  const x = (i: number) => L + (n === 1 ? w / 2 : (i / (n - 1)) * w);
  const y = (v: number) => T + h * (1 - v / maxP);
  const bw = Math.max(2, Math.min(18, (w / Math.max(1, n)) * 0.55));

  const points = prompts.map((p, i) => `${x(i).toFixed(1)},${y(p).toFixed(1)}`).join(' ');
  const areaPoints = `${x(0).toFixed(1)},${(T + h).toFixed(1)} ${points} ${x(n - 1).toFixed(1)},${(T + h).toFixed(1)}`;
  const stepEvery = Math.max(1, Math.ceil(n / 10));

  const clampStepX = (step: number) => x(Math.min(n - 1, Math.max(0, step - 1)));

  const handleMove = (ev: React.MouseEvent<SVGRectElement>) => {
    const rect = ev.currentTarget.getBoundingClientRect();
    const frac = Math.min(1, Math.max(0, (ev.clientX - rect.left) / rect.width));
    setHoverIdx(n === 1 ? 0 : Math.round(frac * (n - 1)));
  };

  const activeStep = hoverIdx != null ? hoverIdx + 1 : null;
  const delta = hoverIdx != null && hoverIdx > 0 ? prompts[hoverIdx] - prompts[hoverIdx - 1] : null;
  const tipX = hoverIdx != null ? x(hoverIdx) : 0;
  const tipOnLeft = tipX > width * 0.62;

  return (
    <div
      className="rounded-lg p-3"
      style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}
    >
      <div className="flex items-center justify-between gap-2 mb-2 flex-wrap">
        <span className="text-[12px] font-semibold">Context &amp; cost by step</span>
        <div className="flex items-center gap-3 text-[11px]" style={{ color: 'var(--fg-muted)' }}>
          <span className="inline-flex items-center gap-1">
            <span className="w-2.5 h-0.5 rounded" style={{ background: 'var(--accent)' }} />
            prompt
          </span>
          {topC > 0 && (
            <span className="inline-flex items-center gap-1">
              <span className="w-2 h-2 rounded-sm opacity-40" style={{ background: 'var(--fg-muted)' }} />
              cost
            </span>
          )}
          {card.trims.length > 0 && (
            <span className="inline-flex items-center gap-1" style={{ color: 'var(--warn)' }}>
              <span className="w-2 h-0.5" style={{ background: 'var(--warn)' }} />
              trim
            </span>
          )}
          {card.compactions.length > 0 && (
            <span className="inline-flex items-center gap-1" style={{ color: 'var(--ok)' }}>
              <span className="w-2 h-0.5" style={{ background: 'var(--ok)' }} />
              compact
            </span>
          )}
          {card.switches.length > 0 && (
            <span className="inline-flex items-center gap-1" style={{ color: 'var(--bad)' }}>
              <span className="w-2 h-0.5" style={{ background: 'var(--bad)' }} />
              switch
            </span>
          )}
        </div>
      </div>

      <div ref={wrapRef} className="relative select-none">
        <svg viewBox={`0 0 ${width} ${H}`} className="w-full block" height={H}>
          <defs>
            <linearGradient id="viseAreaGrad" x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stopColor="var(--accent)" stopOpacity="0.22" />
              <stop offset="100%" stopColor="var(--accent)" stopOpacity="0.01" />
            </linearGradient>
          </defs>

          {[0, 1, 2, 3, 4].map((k) => {
            const val = (maxP * k) / 4;
            const yy = y(val);
            return (
              <g key={k}>
                <line x1={L} x2={L + w} y1={yy} y2={yy} stroke="var(--border)" strokeWidth="1" />
                <text x={L - 8} y={yy} textAnchor="end" dominantBaseline="middle" fill="var(--fg-muted)" fontSize="10" className="mono">
                  {kTok(val)}
                </text>
                {topC > 0 && (
                  <text x={L + w + 8} y={yy} textAnchor="start" dominantBaseline="middle" fill="var(--fg-muted)" fontSize="10" className="mono">
                    {usd((topC * k) / 4)}
                  </text>
                )}
              </g>
            );
          })}

          {prompts.map((_, i) =>
            i % stepEvery === 0 || i === n - 1 ? (
              <text key={i} x={x(i)} y={H - 6} textAnchor="middle" fill="var(--fg-muted)" fontSize="10" className="mono">
                {i + 1}
              </text>
            ) : null,
          )}

          {topC > 0 &&
            costs.map((c, i) => {
              if (c <= 0) return null;
              const bh = (c / topC) * h;
              return (
                <rect
                  key={i}
                  x={x(i) - bw / 2}
                  y={T + h - bh}
                  width={bw}
                  height={bh}
                  rx="1.5"
                  fill="var(--fg-muted)"
                  opacity={hoverIdx === i ? 0.5 : 0.22}
                />
              );
            })}

          <polygon points={areaPoints} fill="url(#viseAreaGrad)" />
          <polyline points={points} fill="none" stroke="var(--accent)" strokeWidth="1.75" strokeLinejoin="round" />

          {card.trims.map((tr, i) => (
            <line key={`tr-${i}`} x1={clampStepX(tr.step)} x2={clampStepX(tr.step)} y1={T} y2={T + h} stroke="var(--warn)" strokeWidth="1.25" />
          ))}
          {card.compactions.map((c, i) => (
            <line key={`cp-${i}`} x1={clampStepX(c.step)} x2={clampStepX(c.step)} y1={T} y2={T + h} stroke="var(--ok)" strokeWidth="2" />
          ))}
          {card.switches.map((sw, i) => (
            <line key={`sw-${i}`} x1={clampStepX(sw.step)} x2={clampStepX(sw.step)} y1={T} y2={T + h} stroke="var(--bad)" strokeWidth="1.25" strokeDasharray="3 3" />
          ))}

          {hoverIdx != null && (
            <g>
              <line x1={x(hoverIdx)} x2={x(hoverIdx)} y1={T} y2={T + h} stroke="var(--fg-muted)" strokeWidth="1" strokeDasharray="2 2" />
              <circle cx={x(hoverIdx)} cy={y(prompts[hoverIdx])} r="4" fill="var(--accent)" stroke="var(--surface)" strokeWidth="1.5" />
            </g>
          )}

          <rect
            x={L}
            y={T}
            width={w}
            height={h}
            fill="transparent"
            className="cursor-crosshair"
            onMouseMove={handleMove}
            onMouseLeave={() => setHoverIdx(null)}
            onClick={() => {
              if (activeStep != null) onSelectStep(activeStep);
            }}
          />
        </svg>

        {hoverIdx != null && activeStep != null && (
          <div
            className="absolute top-2 pointer-events-none rounded-md px-2.5 py-1.5 text-[11px] mono shadow-lg z-10"
            style={{
              background: 'var(--elevated)',
              border: '1px solid var(--border-strong)',
              left: tipOnLeft ? undefined : Math.min(width - 230, tipX + 12),
              right: tipOnLeft ? Math.max(12, width - tipX + 12) : undefined,
              maxWidth: 260,
            }}
          >
            <div className="font-semibold">
              step {activeStep} · {kTok(prompts[hoverIdx])} tok
              {delta != null && (
                <span style={{ color: 'var(--fg-muted)' }}> ({delta >= 0 ? '+' : '-'}{kTok(Math.abs(delta))})</span>
              )}
            </div>
            {costs[hoverIdx] > 0 && <div style={{ color: 'var(--fg-secondary)' }}>cost {usd(costs[hoverIdx])}</div>}
            {card.trims.filter((t) => t.step === activeStep).map((t, i) => (
              <div key={i} style={{ color: 'var(--warn)' }}>trim: {t.results} results, ~{kTok(t.freedTokens)} freed</div>
            ))}
            {card.compactions.filter((c) => c.step === activeStep).map((c, i) => (
              <div key={i} style={{ color: 'var(--ok)' }}>compact: {kTok(c.promptTokens)} → ~{kTok(c.tokensAfter)}</div>
            ))}
            {card.switches.filter((s) => s.step === activeStep).map((s, i) => (
              <div key={i} style={{ color: 'var(--bad)' }}>switch: {s.from} → {s.to}</div>
            ))}
            {card.gates.filter((g) => g.step === activeStep).map((g, i) => (
              <div key={i} style={{ color: g.passed ? 'var(--ok)' : 'var(--bad)' }}>
                gate {g.gate}: {g.passed ? 'passed' : 'failed'}
              </div>
            ))}
          </div>
        )}
      </div>
      <div className="mt-1 text-[11px]" style={{ color: 'var(--fg-muted)' }}>
        Click any step to jump to it in Timeline &amp; Gates.
      </div>
    </div>
  );
}
