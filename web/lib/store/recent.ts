/** Recent searches, kept on this device only (localStorage), newest first. Storage failures are ignored. */

const KEY = "ss_recent_searches";
export const MAX_RECENT = 8;

export function readRecent(): string[] {
  try {
    const parsed: unknown = JSON.parse(window.localStorage.getItem(KEY) ?? "[]");
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === "string").slice(0, MAX_RECENT) : [];
  } catch {
    return [];
  }
}

function write(values: string[]): string[] {
  try {
    window.localStorage.setItem(KEY, JSON.stringify(values));
  } catch {
    // storage blocked: nothing to remember
  }

  return values;
}

/** Adds a search to the front (case-insensitive duplicates removed) and returns the new list. */
export function addRecent(query: string): string[] {
  const q = query.trim().replace(/\s+/g, " ").slice(0, 80);
  if (!q) {
    return readRecent();
  }

  return write([q, ...readRecent().filter((v) => v.toLowerCase() !== q.toLowerCase())].slice(0, MAX_RECENT));
}

export function removeRecent(query: string): string[] {
  return write(readRecent().filter((v) => v !== query));
}

export function clearRecent(): string[] {
  return write([]);
}
