import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  type Cooldown,
  type ProviderConfig,
  type RateLedger,
  type RunFile,
  type SeatFile,
  UnsupportedFormat,
  parseHealth,
  parseProjects,
  parseProviders,
  parseRate,
  parseRunFile,
  parseSeatFile,
} from './contract.js';
import { errorCode } from './paths.js';

/** One file of the home: its parsed value, or why its format is not known. */
export interface Item<T> {
  file: string;
  value?: T;
  unsupported?: string;
}

export interface SeatItem extends Item<SeatFile> {
  seat: number | null;
}

export interface HomeSnapshot {
  home: string;
  projects: Item<string[]> | null;
  runs: Item<RunFile>[];
  seats: SeatItem[];
  health: Item<Cooldown[]> | null;
  providers: Item<ProviderConfig[]> | null;
  /** Ledgers by file name without extension (the provider's safe name). */
  rates: (Item<RateLedger> & { name: string })[];
}

export function defaultHome(env: NodeJS.ProcessEnv = process.env): string {
  return env.VISE_HOME && env.VISE_HOME.length > 0 ? env.VISE_HOME : path.join(os.homedir(), '.vise');
}

interface Cached {
  stamp: string;
  item: Item<unknown>;
}

/**
 * Reads the Vise home. A file is parsed again only when its size or time changed; a file that cannot be read now
 * (a writer holds it) keeps its previous value.
 */
export class HomeReader {
  private readonly cache = new Map<string, Cached>();

  constructor(readonly home: string) {}

  read(): HomeSnapshot {
    const seen = new Set<string>();
    const projects = this.item(path.join(this.home, 'projects.json'), parseProjects, seen);
    const runs = this.list('runs', '.run')
      .map((f) => this.item(f, parseRunFile, seen))
      .filter((i): i is Item<RunFile> => i !== null);
    const seats = this.list('seats', '.holder')
      .map((f) => this.item(f, parseSeatFile, seen))
      .filter((i): i is Item<SeatFile> => i !== null)
      .map((i) => ({ ...i, seat: seatNumber(i.file) }));
    const health = this.item(path.join(this.home, 'health.bin'), parseHealth, seen);
    const providers = this.item(path.join(this.home, 'providers.json'), parseProviders, seen);
    const rates = this.list('rate', '.bin')
      .map((f) => this.item(f, parseRate, seen))
      .filter((i): i is Item<RateLedger> => i !== null)
      .map((i) => ({ ...i, name: path.basename(i.file, '.bin') }));
    for (const file of this.cache.keys()) {
      if (!seen.has(file)) this.cache.delete(file);
    }
    return { home: this.home, projects, runs, seats, health, providers, rates };
  }

  private list(dir: string, ext: string): string[] {
    const full = path.join(this.home, dir);
    try {
      return fs
        .readdirSync(full)
        .filter((n) => n.endsWith(ext))
        .sort()
        .map((n) => path.join(full, n));
    } catch {
      return [];
    }
  }

  private item<T>(file: string, parse: (buf: Buffer) => T, seen: Set<string>): Item<T> | null {
    const cached = this.cache.get(file) as { stamp: string; item: Item<T> } | undefined;
    let stamp: string;
    try {
      const st = fs.statSync(file);
      stamp = `${st.mtimeMs}:${st.size}`;
    } catch (e) {
      if (errorCode(e) === 'ENOENT') return null;
      if (cached) seen.add(file);
      return cached?.item ?? null;
    }
    seen.add(file);
    if (cached && cached.stamp === stamp) return cached.item;
    let item: Item<T>;
    try {
      item = { file, value: parse(fs.readFileSync(file)) };
    } catch (e) {
      if (e instanceof UnsupportedFormat) {
        item = { file, unsupported: e.message };
      } else {
        if (errorCode(e) === 'ENOENT') {
          seen.delete(file);
          return null;
        }
        // Locked, half written or damaged: keep what was read before and try again next time.
        return cached?.item ?? null;
      }
    }
    this.cache.set(file, { stamp, item });
    return item;
  }
}

function seatNumber(file: string): number | null {
  const name = path.basename(file, '.holder');
  const n = Number(name.slice(name.lastIndexOf('-') + 1));
  return Number.isInteger(n) ? n : null;
}
