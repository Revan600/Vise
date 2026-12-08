import { AlertCircle, Flame, Layers } from 'lucide-react';
import { formatTime, kTok, pct, usd } from '../format';
import type { CoolingRow, LimitUsage, ProviderRow, SeatRow } from '../types';

function GaugeRow({ label, usage }: { label: string; usage: LimitUsage | null }) {
  if (!usage) {
    return (
      <div className="flex items-center justify-between text-[11px]">
        <span style={{ color: 'var(--fg-muted)' }}>{label}</span>
        <span className="mono" style={{ color: 'var(--fg-muted)' }}>—</span>
      </div>
    );
  }
  const ratio = usage.limit > 0 ? Math.min(1, usage.used / usage.limit) : 0;
  const tone = usage.limit > 0 ? (usage.used >= usage.limit ? 'var(--bad)' : ratio >= 0.8 ? 'var(--warn)' : 'var(--accent)') : 'var(--fg-muted)';
  return (
    <div className="space-y-1">
      <div className="flex items-center justify-between text-[11px]">
        <span style={{ color: 'var(--fg-muted)' }}>{label}</span>
        <span className="mono nums" style={{ color: usage.limit > 0 && ratio >= 0.8 ? tone : 'var(--fg)' }}>
          {kTok(usage.used)}
          <span style={{ color: 'var(--fg-muted)' }}> / {usage.limit > 0 ? kTok(usage.limit) : '∞'}</span>
        </span>
      </div>
      {usage.limit > 0 && (
        <div className="h-1.5 rounded-full overflow-hidden" style={{ background: 'var(--border)' }}>
          <div className="h-full rounded-full transition-all" style={{ width: `${Math.round(ratio * 100)}%`, background: tone }} />
        </div>
      )}
    </div>
  );
}

interface ProvidersViewProps {
  providers: ProviderRow[] | null;
  seats: SeatRow[];
  cooling: CoolingRow[];
}

export function ProvidersView({ providers, seats, cooling }: ProvidersViewProps) {
  const sorted = [...(providers ?? [])].sort((a, b) => Number(Boolean(b.cooling)) - Number(Boolean(a.cooling)) || b.costUsd - a.costUsd || a.name.localeCompare(b.name));

  return (
    <div className="flex-1 overflow-y-auto p-5">
      <div className="max-w-6xl mx-auto space-y-6">
        {/* Provider cards */}
        <section className="space-y-3">
          <div className="flex items-center justify-between">
            <h2 className="text-[12px] font-semibold uppercase tracking-wider m-0" style={{ color: 'var(--fg-muted)' }}>
              Providers ({sorted.length})
            </h2>
          </div>

          {sorted.length === 0 ? (
            <div className="p-8 rounded-lg text-center text-[12px]" style={{ background: 'var(--surface)', border: '1px solid var(--border)', color: 'var(--fg-muted)' }}>
              {providers ? 'No providers found.' : 'Loading providers…'}
            </div>
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-3.5">
              {sorted.map((p) => (
                <div
                  key={p.name}
                  className="rounded-xl p-4 flex flex-col justify-between gap-3"
                  style={{
                    background: 'var(--surface)',
                    border: `1px solid ${p.cooling ? 'var(--warn)' : 'var(--border)'}`,
                    opacity: p.enabled ? 1 : 0.65,
                  }}
                >
                  <div className="space-y-3">
                    {/* Header */}
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0">
                        <div className="flex items-center gap-1.5 flex-wrap">
                          <span className="font-semibold text-[14px] mono truncate">{p.name}</span>
                          {!p.enabled && (
                            <span className="px-1.5 py-0 rounded text-[10px] mono font-medium" style={{ color: 'var(--bad)', background: 'var(--bad-soft)' }}>off</span>
                          )}
                          {p.reviewOnly && (
                            <span className="px-1.5 py-0 rounded text-[10px] mono font-medium" style={{ color: 'var(--review)', background: 'var(--review-soft)' }}>review</span>
                          )}
                          {!p.configured && (
                            <span className="px-1.5 py-0 rounded text-[10px] mono" style={{ color: 'var(--fg-muted)', background: 'var(--hover)' }}>unconfigured</span>
                          )}
                        </div>
                      </div>
                      <span className="mono nums font-semibold text-[13px] shrink-0">{usd(p.costUsd)}</span>
                    </div>

                    {/* Cooling alert */}
                    {p.cooling && (
                      <div
                        className="rounded-md px-2.5 py-2 text-[11px] flex items-start gap-2"
                        style={{ background: 'var(--warn-soft)', color: 'var(--warn)' }}
                      >
                        <Flame className="w-3.5 h-3.5 mt-0.5 shrink-0" />
                        <div className="min-w-0">
                          <div className="font-semibold mono">Cooling until {formatTime(p.cooling.until)}</div>
                          {p.cooling.reason && <div className="opacity-90 break-words mt-0.5">{p.cooling.reason}</div>}
                        </div>
                      </div>
                    )}

                    {/* Gauges */}
                    {p.rateUnsupported ? (
                      <div className="text-[11px] flex items-center gap-1.5" style={{ color: 'var(--warn)' }}>
                        <AlertCircle className="w-3.5 h-3.5" />
                        rate ledger: {p.rateUnsupported}
                      </div>
                    ) : (
                      <div className="space-y-2">
                        <GaugeRow label="Seats" usage={{ used: p.seatsTaken, limit: p.maxConcurrent }} />
                        <GaugeRow label="RPM" usage={p.rpm} />
                        <GaugeRow label="TPM" usage={p.tpm} />
                        <GaugeRow label="Today / RPD" usage={p.rpd} />
                      </div>
                    )}
                  </div>

                  {/* Footer metrics */}
                  <div
                    className="grid grid-cols-3 gap-2 pt-2.5 text-[11px] mono nums"
                    style={{ borderTop: '1px solid var(--border)' }}
                  >
                    <div>
                      <div style={{ color: 'var(--fg-muted)' }} className="text-[10px]">RUNS</div>
                      <div className="font-semibold">{p.runs}</div>
                    </div>
                    <div>
                      <div style={{ color: 'var(--fg-muted)' }} className="text-[10px]">STEPS</div>
                      <div className="font-semibold">{p.steps}</div>
                    </div>
                    <div>
                      <div style={{ color: 'var(--fg-muted)' }} className="text-[10px]">CACHE</div>
                      <div className="font-semibold">{pct(p.cacheHit)}</div>
                    </div>
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>

        {/* Active seats & Cooling tables */}
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <section className="space-y-2">
            <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0 flex items-center gap-1.5" style={{ color: 'var(--fg-muted)' }}>
              <Layers className="w-3.5 h-3.5" />
              Active seats ({seats.length})
            </h3>
            <div className="rounded-lg overflow-hidden" style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}>
              {seats.length === 0 ? (
                <div className="p-4 text-[12px]" style={{ color: 'var(--fg-muted)' }}>No seats currently taken.</div>
              ) : (
                seats.map((s, i) => (
                  <div
                    key={i}
                    className="flex items-center justify-between gap-2 px-3 py-2 text-[12px] mono"
                    style={{ borderBottom: i === seats.length - 1 ? 'none' : '1px solid var(--border)' }}
                  >
                    {s.unsupported ? (
                      <span style={{ color: 'var(--warn)' }}>{s.provider}: unsupported format</span>
                    ) : (
                      <>
                        <div className="min-w-0 truncate">
                          <span className="font-semibold">{s.provider}</span>
                          <span style={{ color: 'var(--fg-muted)' }}> seat {s.seat == null ? '?' : s.seat + 1}</span>
                          {s.run && <span style={{ color: 'var(--fg-secondary)' }}> · {s.run}</span>}
                        </div>
                        <div className="text-[11px] shrink-0" style={{ color: 'var(--fg-muted)' }}>
                          pid {s.pid} · {formatTime(s.since)}
                        </div>
                      </>
                    )}
                  </div>
                ))
              )}
            </div>
          </section>

          <section className="space-y-2">
            <h3 className="text-[11px] font-semibold uppercase tracking-wider m-0 flex items-center gap-1.5" style={{ color: 'var(--fg-muted)' }}>
              <Flame className="w-3.5 h-3.5" />
              Cooling ({cooling.length})
            </h3>
            <div className="rounded-lg overflow-hidden" style={{ background: 'var(--surface)', border: '1px solid var(--border)' }}>
              {cooling.length === 0 ? (
                <div className="p-4 text-[12px]" style={{ color: 'var(--fg-muted)' }}>All providers healthy.</div>
              ) : (
                cooling.map((c, i) => (
                  <div
                    key={i}
                    className="px-3 py-2 text-[12px] space-y-0.5"
                    style={{ borderBottom: i === cooling.length - 1 ? 'none' : '1px solid var(--border)' }}
                  >
                    <div className="flex items-center justify-between mono">
                      <span className="font-semibold">{c.provider}</span>
                      <span className="text-[11px]" style={{ color: 'var(--warn)' }}>until {formatTime(c.until)}</span>
                    </div>
                    <div className="text-[11px] break-words" style={{ color: 'var(--fg-secondary)' }}>{c.reason}</div>
                  </div>
                ))
              )}
            </div>
          </section>
        </div>
      </div>
    </div>
  );
}
