import { createHmac, timingSafeEqual } from "node:crypto";

/** A signed revalidation call older (or further in the future) than this is refused, so a captured request cannot be replayed. */
export const MAX_SKEW_SECONDS = 300;

/**
 * Checks the worker's signature: hex HMAC-SHA256 of "{timestamp}.{body}" with the shared secret (REVALIDATE_SECRET here,
 * Revalidate__Secret in the worker).
 */
export function verifyRevalidation(
  secret: string,
  timestamp: string | null,
  body: string,
  signature: string | null,
  nowSeconds: number,
): boolean {
  if (!secret || !timestamp || !signature || !/^\d{1,12}$/.test(timestamp)) {
    return false;
  }

  if (Math.abs(nowSeconds - Number(timestamp)) > MAX_SKEW_SECONDS) {
    return false;
  }

  const expected = Buffer.from(createHmac("sha256", secret).update(`${timestamp}.${body}`).digest("hex"));
  const given = Buffer.from(signature.toLowerCase());
  return given.length === expected.length && timingSafeEqual(given, expected);
}

/** The tags to revalidate from {"tags": [...]}: strings of 1-256 characters, at most 50. */
export function parseTags(body: string): string[] {
  try {
    const parsed = JSON.parse(body) as { tags?: unknown };
    if (!Array.isArray(parsed.tags)) {
      return [];
    }

    return [...new Set(parsed.tags.filter((t): t is string => typeof t === "string" && t.length > 0 && t.length <= 256))].slice(0, 50);
  } catch {
    return [];
  }
}
