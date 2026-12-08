import { statusTone } from '../format';

export function StatusDot({ status, endStatus, size = 'sm' }: { status: string; endStatus?: string | null; size?: 'sm' | 'md' }) {
  const tone = statusTone(status, endStatus);
  const color =
    tone === 'running' ? 'var(--accent)'
      : tone === 'ok' ? 'var(--ok)'
      : tone === 'warn' ? 'var(--warn)'
      : 'var(--bad)';
  const dim = size === 'md' ? 'w-2.5 h-2.5' : 'w-2 h-2';
  return (
    <span
      className={`inline-block rounded-full shrink-0 ${dim} ${tone === 'running' ? 'live-dot' : ''}`}
      style={{ backgroundColor: color, boxShadow: tone === 'running' ? '0 0 0 3px var(--accent-soft)' : undefined }}
    />
  );
}

export function StatusPill({ status, endStatus, label }: { status: string; endStatus?: string | null; label?: string }) {
  const tone = statusTone(status, endStatus);
  const styles =
    tone === 'running' ? { color: 'var(--accent)', background: 'var(--accent-soft)' }
      : tone === 'ok' ? { color: 'var(--ok)', background: 'var(--ok-soft)' }
      : tone === 'warn' ? { color: 'var(--warn)', background: 'var(--warn-soft)' }
      : { color: 'var(--bad)', background: 'var(--bad-soft)' };
  const text = label ?? (status === 'ended' ? (endStatus || 'ended') : status);
  return (
    <span
      className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded-full text-[11px] font-medium mono leading-tight whitespace-nowrap"
      style={styles}
    >
      <StatusDot status={status} endStatus={endStatus} />
      {text}
    </span>
  );
}

export function ModePill({ mode, review }: { mode: string | null; review?: boolean }) {
  if (!mode && !review) return null;
  const isReview = review || mode === 'review';
  return (
    <span
      className="inline-flex items-center px-1.5 py-0.5 rounded text-[10px] font-medium mono uppercase tracking-wide whitespace-nowrap"
      style={
        isReview
          ? { color: 'var(--review)', background: 'var(--review-soft)' }
          : { color: 'var(--fg-secondary)', background: 'var(--hover)' }
      }
    >
      {mode || 'review'}
    </span>
  );
}
