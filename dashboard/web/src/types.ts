export type RunStatus = 'running' | 'ended' | 'silent' | 'unsupported';

export interface Tokens {
  input: number;
  cacheRead: number;
  cacheWrite: number;
  output: number;
}

export interface RunRow {
  journal: string;
  project: string;
  zone: string;
  sessionZone: string;
  round: number | null;
  reviewRun: boolean;
  parent: string | null;
  start: string;
  mode: string | null;
  provider: string | null;
  model: string | null;
  servedBy: string | null;
  seat: { n: number; of: number } | null;
  waitingSeat: boolean;
  steps: number;
  costUsd: number;
  tokens: Tokens;
  status: RunStatus;
  endStatus: string | null;
  endedAt: string | null;
  doing: string | null;
  lastEventAt: string | null;
  silentMs: number | null;
  wallMs: number | null;
  pid: number | null;
  runId: string | null;
  warnings: number;
  switches: number;
  trims: number;
  compactions: number;
  hasReport: boolean;
  unsupported: string | null;
  context: { now: number; peak: number } | null;
}

export interface Kpis {
  running: number;
  waitingSeat: number;
  endedTodayOk: number;
  endedTodayNotOk: number;
  costToday: number;
  costWindow: number;
  cacheHit: number | null;
}

export interface ProjectRow {
  root: string;
  runs: number;
  ok: number;
  notOk: number;
  running: number;
  costUsd: number;
  lastRun: string | null;
}

export interface SeatRow {
  provider: string;
  seat: number | null;
  pid: number | null;
  since: string | null;
  run: string | null;
  unsupported: string | null;
}

export interface CoolingRow {
  provider: string;
  until: string;
  reason: string;
}

export interface DashboardState {
  generatedAt: string;
  home: string;
  days: number;
  project: string | null;
  projects: string[];
  problems: string[];
  kpis: Kpis;
  runs: RunRow[];
  projectRows: ProjectRow[];
  seats: SeatRow[];
  cooling: CoolingRow[];
}

export interface LimitUsage {
  used: number;
  limit: number;
}

export interface ProviderRow {
  name: string;
  configured: boolean;
  enabled: boolean;
  reviewOnly: boolean;
  seatsTaken: number;
  maxConcurrent: number;
  rpm: LimitUsage | null;
  tpm: LimitUsage | null;
  rpd: LimitUsage | null;
  rateUnsupported: string | null;
  cooling: { until: string; reason: string } | null;
  runs: number;
  steps: number;
  costUsd: number;
  cacheHit: number | null;
}

export interface JournalSummary {
  unsupported: string | null;
  zone: string | null;
  mode: string | null;
  provider: string | null;
  model: string | null;
  servedBy: string | null;
  firstTs: string | null;
  lastTs: string | null;
  steps: number;
  costUsd: number;
  tokens: Tokens;
  end: { status: string; wallMs: number; ts: string } | null;
  warnings: number;
  switches: number;
  modelMs: number;
  prompts: number[];
  trims: { step: number; freed: number }[];
  compactions: { step: number; before: number; after: number }[];
  providerPath: { provider: string; step: number }[];
  seat: { provider: string; seat: number } | null;
  firstEditStep: number | null;
}

export interface KeyEvent {
  ts: string;
  step: number;
  kind: string;
  text: string;
}

export interface ReviewRound {
  journal: string;
  round: number;
  provider: string | null;
  status: string | null;
  steps: number;
  costUsd: number;
  gatesPassed: number;
  gatesFailed: number;
  verdict: string | null;
}

export interface GateEvent {
  ts: string;
  step: number;
  gate: string;
  passed: boolean;
  feedback: string;
}

export interface CompactionEvent {
  ts: string;
  step: number;
  promptTokens: number;
  tokensAfter: number;
  tailTurns: number;
  notesWords: number;
  notesFrom: string;
  attempts: number;
  costUsd: number;
  notes: string;
  state: string;
}

export interface SwitchEvent {
  ts: string;
  step: number;
  from: string;
  to: string;
  model: string;
  reason: string;
}

export interface TrimEvent {
  ts: string;
  step: number;
  results: number;
  promptTokens: number;
  freedTokens: number;
}

export interface TranscriptBlock {
  type: string;
  text?: string;
  name?: string;
  input?: string;
  error?: boolean;
  chars?: number;
}

export interface Transcript {
  messages: { role: string; blocks: TranscriptBlock[] }[];
  skipped: number;
}

export interface RunCard {
  journal: string;
  zone: string;
  running: boolean;
  status: string;
  providerPath: string;
  summary: JournalSummary;
  timeline: KeyEvent[];
  warnings: { ts: string; text: string }[];
  gates: GateEvent[];
  switches: SwitchEvent[];
  trims: TrimEvent[];
  compactions: CompactionEvent[];
  reviews: ReviewRound[];
  costBySteps: number[];
  diff: { text: string; bytes: number; truncated: boolean } | null;
  report: string | null;
  transcript: Transcript | null;
}
