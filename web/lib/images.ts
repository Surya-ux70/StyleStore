/**
 * Responsive photos straight from the worker's sizes (LLD section 14), without the Next.js image optimiser. Every upload is
 * written in every size of its recipe, as AVIF and WebP, under "{prefix}-{size}.{format}" (a size wider than the photo is
 * written at the photo's own width), so a srcset can list them all.
 */

import { mediaUrl, type VariantKeys } from "./media";

/** Product and look photos, 4:5 portrait (also the mobile hero crop). */
export const PORTRAIT_WIDTHS: Record<string, number> = { thumb: 200, card: 480, card2x: 960, detail: 1200, zoom: 2000 };

/** Desktop banners and article images, 16:9. */
export const WIDE_WIDTHS: Record<string, number> = { thumb: 320, small: 640, medium: 1280, large: 1920 };

/** Wide photos have sizes portrait ones lack (small, medium, large); "thumb" exists in both with different widths. */
function widthsFor(keys: VariantKeys): Record<string, number> {
  return "small" in keys || "medium" in keys || "large" in keys ? WIDE_WIDTHS : PORTRAIT_WIDTHS;
}

/** "url 480w, url 960w" for the given sizes that exist, in the requested format (WebP when AVIF is missing). */
export function srcSet(keys: VariantKeys | null | undefined, format: "avif" | "webp", sizes: string[]): string {
  if (!keys) {
    return "";
  }

  const widths = widthsFor(keys);
  return sizes
    .filter((size) => keys[size] && widths[size])
    .map((size) => `${mediaUrl((format === "avif" ? keys[size].avif : undefined) ?? keys[size].webp ?? keys[size].avif ?? "")} ${widths[size]}w`)
    .join(", ");
}

/** The single URL to use as the img fallback: the first size that exists, WebP preferred. */
export function fallbackSrc(keys: VariantKeys | null | undefined, sizes: string[]): string | null {
  if (!keys) {
    return null;
  }

  for (const size of [...sizes, ...Object.keys(keys)]) {
    const key = keys[size]?.webp ?? keys[size]?.avif;
    if (key) {
      return mediaUrl(key);
    }
  }

  return null;
}

const KEY_PATTERN = /^(.*)-(thumb|card|card2x|detail|zoom|small|medium|large)\.(webp|avif)$/;

/**
 * All sizes of the photo one stored key belongs to (page-builder blocks keep a single key, e.g. ".../abc-large.webp").
 * Portrait or wide is told by the stored size's name. Null when the key does not follow the worker's naming.
 */
export function siblingKeys(key: string | null | undefined): VariantKeys | null {
  const match = key ? KEY_PATTERN.exec(key) : null;
  if (!match) {
    return null;
  }

  const [, prefix, size] = match;
  const names = Object.keys(size in WIDE_WIDTHS ? WIDE_WIDTHS : PORTRAIT_WIDTHS);
  return Object.fromEntries(names.map((name) => [name, { avif: `${prefix}-${name}.avif`, webp: `${prefix}-${name}.webp` }]));
}
