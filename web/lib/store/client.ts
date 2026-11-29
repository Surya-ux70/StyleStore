/**
 * Store data fetched in the browser (same origin, /api/...): filtered listings and further pages, live stock, search
 * suggestions, the pincode check, and the signed-in shopper's wishlist and stock alerts.
 */

import { api, ApiError } from "@/lib/api";
import type { Availability, FacetResult, ProductDetail, ProductPage, Serviceability, Suggestions, Wishlist } from "./types";

async function getJson<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { headers: { Accept: "application/json" }, credentials: "same-origin", ...init });
  if (!response.ok) {
    let body: { code?: string; title?: string; errors?: Record<string, string[]> } = {};
    try {
      body = await response.json();
    } catch {
      // not JSON: keep the defaults
    }

    throw new ApiError({ status: response.status, code: body.code ?? "UNKNOWN", title: body.title ?? "Something went wrong", errors: body.errors });
  }

  return (await response.json()) as T;
}

/** Listing pages may come from the browser's HTTP cache: the API marks them public for 60 seconds. */
export const fetchProducts = (query: string, signal?: AbortSignal) => getJson<ProductPage>(`/api/v1/catalog/products?${query}`, { signal });

export const fetchFacets = (query: string, signal?: AbortSignal) => getJson<FacetResult>(`/api/v1/catalog/facets?${query}`, { signal });

/** Static product data (colours, sizes, photos), e.g. for the quick-add sheet. */
export const fetchProductDetail = (slug: string, signal?: AbortSignal) => getJson<ProductDetail>(`/api/v1/catalog/products/${encodeURIComponent(slug)}`, { signal });

/** Live price and stock: never from a cache. */
export const fetchAvailability = (productId: string, signal?: AbortSignal) => getJson<Availability>(`/api/v1/catalog/products/${productId}/availability`, { signal, cache: "no-store" });

export const fetchSuggestions = (q: string, signal?: AbortSignal) => getJson<Suggestions>(`/api/v1/search/suggest?q=${encodeURIComponent(q)}`, { signal });

export const checkPincode = (pincode: string) => getJson<Serviceability>(`/api/v1/shipping/serviceability?pincode=${encodeURIComponent(pincode)}`);

export const fetchWishlist = () => api<Wishlist>("/api/v1/account/wishlist");

export const addToWishlist = (productId: string) => api("/api/v1/account/wishlist", { method: "POST", body: { productId } });

export const removeFromWishlist = (productId: string) => api(`/api/v1/account/wishlist/${productId}`, { method: "DELETE" });

export const requestStockAlert = (variantId: string) => api("/api/v1/account/stock-alerts", { method: "POST", body: { variantId } });
