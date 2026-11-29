/**
 * Store data for server components, cached with Cache Components ("use cache") and tagged so the worker's RevalidatePages
 * job can refresh it (tags: navigation, home, page:{key}, catalog, product:{id}; see /api/revalidate).
 *
 * Successful answers are kept for hours (the tags make changes show at once). When the API cannot be reached, for example
 * during `next build` in CI, the empty answer is kept for seconds: Next.js then leaves that part out of the prerendered
 * page and renders it per request, so every component that awaits these functions must sit inside a <Suspense> boundary.
 * A 404 (unknown slug) is a real answer and is cached like data.
 */

import { cacheLife, cacheTag } from "next/cache";
import type { FacetResult, ListingInfo, Navigation, ProductDetail, ProductPage, StorePage } from "./types";

const TIMEOUT_MS = 8000;

function apiBase(): string {
  return (process.env.API_INTERNAL_URL || "http://localhost:5080").replace(/\/$/, "");
}

type Result<T> = { ok: true; data: T } | { ok: true; data: null; notFound: true } | { ok: false };

/** GET from the API on the internal network. Never throws: unreachable API or a server error is { ok: false }. */
async function get<T>(path: string): Promise<Result<T>> {
  try {
    const response = await fetch(`${apiBase()}${path}`, { headers: { Accept: "application/json" }, signal: AbortSignal.timeout(TIMEOUT_MS) });
    if (response.status === 404) {
      return { ok: true, data: null, notFound: true };
    }

    if (!response.ok) {
      return { ok: false };
    }

    return { ok: true, data: (await response.json()) as T };
  } catch {
    return { ok: false };
  }
}

/** Keeps a good answer for hours and a failure for seconds (see the file comment). */
function lifetime(result: Result<unknown>) {
  if (result.ok) {
    cacheLife("hours");
  } else {
    cacheLife("seconds");
  }
}

export async function getNavigation(): Promise<Navigation> {
  "use cache";
  cacheTag("navigation");
  const result = await get<Navigation>("/api/v1/content/navigation");
  lifetime(result);
  return result.ok && result.data ? result.data : { menu: [], offers: [] };
}

/** A published page (home, campaigns, policies); page is null when there is none with that key (or the API is down). */
export async function getPage(key: string): Promise<{ page: StorePage | null; reachable: boolean }> {
  "use cache";
  cacheTag(`page:${key}`, ...(key === "home" ? ["home", "catalog"] : []));
  const result = await get<StorePage>(`/api/v1/content/pages/${encodeURIComponent(key)}`);
  lifetime(result);
  return { page: result.ok ? result.data : null, reachable: result.ok };
}

/** Title, breadcrumb and subcategories of a listing slug; null when the slug is unknown (or the API is down). */
export async function getListingInfo(slug: string): Promise<{ info: ListingInfo | null; reachable: boolean }> {
  "use cache";
  cacheTag("catalog");
  const result = await get<ListingInfo>(`/api/v1/catalog/listings/${encodeURIComponent(slug)}`);
  lifetime(result);
  return { info: result.ok ? result.data : null, reachable: result.ok };
}

/** A listing page as the API returns it for the given query string (filters, sort, limit). Empty when unreachable. */
export async function getProducts(query: string): Promise<ProductPage> {
  "use cache";
  cacheTag("catalog");
  const result = await get<ProductPage>(`/api/v1/catalog/products${query ? `?${query}` : ""}`);
  lifetime(result);
  return result.ok && result.data ? result.data : { items: [], nextCursor: null, total: 0 };
}

export async function getFacets(query: string): Promise<FacetResult> {
  "use cache";
  cacheTag("catalog");
  const result = await get<FacetResult>(`/api/v1/catalog/facets${query ? `?${query}` : ""}`);
  lifetime(result);
  return result.ok && result.data ? result.data : { facets: [] };
}

/** Static product data (no live price or stock); null when the product is unknown or not published. */
export async function getProduct(slug: string): Promise<{ product: ProductDetail | null; reachable: boolean }> {
  "use cache";
  cacheTag("catalog");
  const result = await get<ProductDetail>(`/api/v1/catalog/products/${encodeURIComponent(slug)}`);
  if (result.ok && result.data) {
    cacheTag(`product:${result.data.id}`);
  }

  lifetime(result);
  return { product: result.ok ? result.data : null, reachable: result.ok };
}

/** Slugs to prerender at build time (the newest products); a placeholder when the API cannot be reached. */
export async function getProductSlugsForBuild(limit = 24): Promise<string[]> {
  const result = await get<ProductPage>(`/api/v1/catalog/products?sort=newest&limit=${limit}`);
  return result.ok && result.data && result.data.items.length > 0 ? result.data.items.map((p) => p.slug) : [];
}

/** Category and collection slugs to prerender at build time (from the menu). */
export async function getListingSlugsForBuild(): Promise<string[]> {
  const result = await get<Navigation>("/api/v1/content/navigation");
  if (!result.ok || !result.data) {
    return [];
  }

  const slugs: string[] = [];
  const walk = (items: Navigation["menu"]) =>
    items.forEach((item) => {
      if (item.slug && item.type !== "link") slugs.push(item.slug);
      walk(item.children);
    });
  walk(result.data.menu);
  return [...new Set(slugs)];
}
