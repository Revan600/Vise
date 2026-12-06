import path from 'node:path';

const caseless = process.platform === 'win32';

/** A comparable form of a path: absolute, and lower-case where the file system ignores case. */
export function pathKey(p: string): string {
  const full = path.resolve(p);
  return caseless ? full.toLowerCase() : full;
}

/** Whether `child` lies strictly below `parent`. */
export function isBelow(child: string, parent: string): boolean {
  const rel = path.relative(pathKey(parent), pathKey(child));
  return rel !== '' && !rel.startsWith('..') && !path.isAbsolute(rel);
}

export function errorCode(e: unknown): string | undefined {
  return typeof e === 'object' && e !== null && 'code' in e ? String((e as { code: unknown }).code) : undefined;
}
