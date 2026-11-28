/**
 * Processed photo URLs. Keys come from the API (media.variant_keys: {"card": {"avif": "...", "webp": "..."}}). In local
 * development the API serves them at /media/{key} (proxied by next.config); in production NEXT_PUBLIC_MEDIA_BASE_URL is
 * the R2 media domain.
 */

export type VariantKeys = Record<string, { avif?: string; webp?: string }>;

const base = (process.env.NEXT_PUBLIC_MEDIA_BASE_URL || "/media").replace(/\/$/, "");

export function mediaUrl(key: string): string {
  return `${base}/${key.replace(/^\//, "")}`;
}

/** The URL of one size (falling back to the next larger, then any), WebP by default. Null before processing. */
export function variantUrl(keys: VariantKeys | null | undefined, size: string, format: "webp" | "avif" = "webp"): string | null {
  if (!keys) {
    return null;
  }

  const order = ["thumb", "card", "card2x", "small", "detail", "medium", "zoom", "large"];
  const start = Math.max(order.indexOf(size), 0);
  const candidates = [size, ...order.slice(start + 1), ...Object.keys(keys)];
  for (const name of candidates) {
    const key = keys[name]?.[format] ?? keys[name]?.webp;
    if (key) {
      return mediaUrl(key);
    }
  }

  return null;
}
