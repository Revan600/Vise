import type { JournalSummary } from './journal.js';

/** Most points a row's sparkline carries; a longer run keeps the largest prompt of each bucket of steps. */
export const SPARK_POINTS = 48;

/** Prompt tokens by step, cut to SPARK_POINTS, with the steps of trims and provider switches. */
export interface Spark {
  steps: number;
  max: number;
  /** Point i covers steps from i * steps / points.length + 1. */
  points: number[];
  trims: number[];
  switches: number[];
}

export function spark(s: JournalSummary | null): Spark {
  const prompts = s?.prompts ?? [];
  const steps = prompts.length;
  let points: number[];
  if (steps <= SPARK_POINTS) {
    points = prompts.slice();
  } else {
    points = new Array<number>(SPARK_POINTS).fill(0);
    for (let i = 0; i < steps; i++) {
      const b = Math.floor((i * SPARK_POINTS) / steps);
      if (prompts[i] > points[b]) points[b] = prompts[i];
    }
  }
  let max = 0;
  for (const p of points) if (p > max) max = p;
  return {
    steps,
    max,
    points,
    trims: s?.trims.map((t) => t.step) ?? [],
    switches: s?.providerPath.slice(1).map((p) => p.step) ?? [],
  };
}
