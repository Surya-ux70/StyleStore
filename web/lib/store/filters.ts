/**
 * Listing filters and sort as they live in the page URL (shareable: /collections/shirts?size=M&size=L&sort=price_asc) and
 * as the catalog API takes them. Values are kept in a stable order so the same choice always gives the same URL (and the
 * same cached API response).
 */

export type SortKey = "newest" | "popular" | "price_asc" | "price_desc" | "relevance";

export type Filters = {
  sizes: string[];
  colours: string[];
  fits: string[];
  /** Paise, as the API takes them. */
  priceMin: number | null;
  priceMax: number | null;
  sort: SortKey | null;
};

/** Products per listing page (the API allows up to 60). Shared by server pages and the listing view. */
export const PAGE_SIZE = 24;

export const EMPTY_FILTERS: Filters = { sizes: [], colours: [], fits: [], priceMin: null, priceMax: null, sort: null };

export const SORTS: { key: SortKey; label: string }[] = [
  { key: "newest", label: "New arrivals" },
  { key: "popular", label: "Popular" },
  { key: "price_asc", label: "Price: low to high" },
  { key: "price_desc", label: "Price: high to low" },
];

/** Price bands offered as chips (paise; null means open-ended). */
export const PRICE_BANDS: { label: string; min: number | null; max: number | null }[] = [
  { label: "Under ₹1,000", min: null, max: 99_900 },
  { label: "₹1,000 – ₹1,999", min: 100_000, max: 199_900 },
  { label: "₹2,000 – ₹2,999", min: 200_000, max: 299_900 },
  { label: "₹3,000 and above", min: 300_000, max: null },
];

const SORT_KEYS = new Set<string>(["newest", "popular", "price_asc", "price_desc", "relevance"]);

function many(params: URLSearchParams, name: string, normalise: (v: string) => string): string[] {
  const values = [...params.getAll(name), ...params.getAll(`${name}[]`)].flatMap((v) => v.split(",")).map((v) => normalise(v.trim())).filter((v) => v.length > 0 && v.length <= 40);
  return [...new Set(values)].slice(0, 20);
}

function money(params: URLSearchParams, name: string): number | null {
  const text = params.get(name);
  return text && /^\d{1,10}$/.test(text) ? Number(text) : null;
}

/** Reads the filters from a page URL's query. Unknown or malformed values are ignored rather than breaking the page. */
export function parseFilters(search: string | URLSearchParams): Filters {
  const params = typeof search === "string" ? new URLSearchParams(search) : search;
  const sort = params.get("sort");
  let priceMin = money(params, "priceMin");
  let priceMax = money(params, "priceMax");
  if (priceMin !== null && priceMax !== null && priceMin > priceMax) {
    [priceMin, priceMax] = [priceMax, priceMin];
  }

  return {
    sizes: many(params, "size", (v) => v.toUpperCase()),
    colours: many(params, "colour", (v) => v.toLowerCase()),
    fits: many(params, "fit", (v) => v.toLowerCase()),
    priceMin,
    priceMax,
    sort: sort && SORT_KEYS.has(sort) ? (sort as SortKey) : null,
  };
}

/** The filters as query parameters, in a fixed order (size, colour, fit, price, sort); sort is left out when it is the default. */
export function filterParams(filters: Filters, defaultSort: SortKey = "newest"): URLSearchParams {
  const params = new URLSearchParams();
  [...filters.sizes].sort().forEach((v) => params.append("size", v));
  [...filters.colours].sort().forEach((v) => params.append("colour", v));
  [...filters.fits].sort().forEach((v) => params.append("fit", v));
  if (filters.priceMin !== null) params.set("priceMin", String(filters.priceMin));
  if (filters.priceMax !== null) params.set("priceMax", String(filters.priceMax));
  if (filters.sort && filters.sort !== defaultSort) params.set("sort", filters.sort);
  return params;
}

/** The page URL for these filters: "/collections/shirts?size=M&sort=price_asc", or just the path when nothing is chosen. */
export function filtersUrl(pathname: string, filters: Filters, defaultSort: SortKey = "newest", extra?: Record<string, string>): string {
  const params = new URLSearchParams(extra);
  filterParams(filters, defaultSort).forEach((value, key) => params.append(key, value));
  const query = params.toString();
  return query ? `${pathname}?${query}` : pathname;
}

/** Where the listing's products come from: a category or collection slug, or a search. */
export type ListingScope = { category?: string; collection?: string; q?: string };

/** The catalog API query for a scope, filters, page size and cursor. */
export function apiQuery(scope: ListingScope, filters: Filters, options: { limit?: number; cursor?: string | null; forFacets?: boolean } = {}): string {
  const params = new URLSearchParams();
  if (scope.category) params.set("category", scope.category);
  if (scope.collection) params.set("collection", scope.collection);
  if (scope.q) params.set("q", scope.q);
  filterParams({ ...filters, sort: null }).forEach((value, key) => params.append(key, value));
  if (!options.forFacets) {
    if (filters.sort) params.set("sort", filters.sort);
    if (options.limit) params.set("limit", String(options.limit));
    if (options.cursor) params.set("cursor", options.cursor);
  }

  return params.toString();
}

/** How many filters are chosen (the badge on the Filter button); sort does not count. */
export function activeFilterCount(filters: Filters): number {
  return filters.sizes.length + filters.colours.length + filters.fits.length + (filters.priceMin !== null || filters.priceMax !== null ? 1 : 0);
}

/** Adds the value when missing, removes it when present. */
export function toggle(values: string[], value: string): string[] {
  return values.includes(value) ? values.filter((v) => v !== value) : [...values, value];
}

export function sameFilters(a: Filters, b: Filters): boolean {
  return filterParams(a).toString() === filterParams(b).toString() && (a.sort ?? null) === (b.sort ?? null);
}
