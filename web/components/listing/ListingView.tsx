"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { analytics, rupees } from "@/lib/analytics";
import { fetchFacets, fetchProducts } from "@/lib/store/client";
import { activeFilterCount, apiQuery, filtersUrl, PAGE_SIZE, parseFilters, SORTS, type Filters, type ListingScope, type SortKey } from "@/lib/store/filters";
import { replaceUrl, useLocationSearch } from "@/lib/store/location";
import type { FacetResult, ProductCard as Card, ProductPage } from "@/lib/store/types";
import { WishlistButton } from "../store/WishlistButton";
import { Button } from "../ui/Button";
import { ProductGridSkeleton } from "../ui/Skeleton";
import { FilterSheet } from "./FilterSheet";
import { ProductCard } from "./ProductCard";
import { QuickAdd } from "./QuickAdd";
import { SortSheet } from "./SortSheet";

type Data = { key: string; items: Card[]; nextCursor: string | null; total: number; facets: FacetResult };

type Props = {
  scope: ListingScope;
  /** The first page without filters, rendered on the server (what search engines and the first paint see). */
  initial?: ProductPage;
  initialFacets?: FacetResult;
  /** The page's path, for shareable filter URLs. */
  pathname: string;
  defaultSort?: SortKey;
  /** Extra query parameters to keep in the URL (q on the search page). */
  keep?: Record<string, string>;
  /** What to show when nothing matches without filters. */
  empty?: React.ReactNode;
};

/**
 * A listing grid (LLD page anatomy): sticky Filter and Sort bar opening sheets, 2 / 3 / 4 columns, infinite scroll with a
 * Load more button. Filters and sort live in the URL, so a filtered page can be shared; the server renders the unfiltered
 * first page and the browser fetches anything else.
 */
export function ListingView({ scope, initial, initialFacets, pathname, defaultSort = "newest", keep, empty }: Props) {
  const search = useLocationSearch();
  const filters = useMemo(() => parseFilters(search), [search]);
  const sort = filters.sort ?? defaultSort;
  const key = apiQuery(scope, { ...filters, sort }, { limit: PAGE_SIZE });

  // Results by query, so going back to an earlier filter (or to none) shows at once.
  const [pages, setPages] = useState<Record<string, Data>>(() => {
    if (!initial) {
      return {};
    }

    const first = apiQuery(scope, { ...parseFilters(""), sort: defaultSort }, { limit: PAGE_SIZE });
    return { [first]: { key: first, ...initial, facets: initialFacets ?? { facets: [] } } };
  });
  const data = pages[key] as Data | undefined;
  const [failedKey, setFailedKey] = useState<string | null>(null);
  const [retry, setRetry] = useState(0);
  const [loadingMore, setLoadingMore] = useState(false);
  const [sheet, setSheet] = useState<"filter" | "sort" | null>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const trackedKey = useRef<string | null>(null);

  // A new filter or sort: fetch its first page and facets (state only changes when they arrive).
  const cached = Boolean(data);
  useEffect(() => {
    if (cached) {
      return;
    }

    const controller = new AbortController();
    Promise.all([fetchProducts(key, controller.signal), fetchFacets(apiQuery(scope, filters, { forFacets: true }), controller.signal)])
      .then(([page, facets]) => setPages((all) => ({ ...all, [key]: { key, ...page, facets } })))
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          console.warn("Listing could not be loaded", error);
          setFailedKey(key);
        }
      });
    return () => controller.abort();
  }, [key, cached, scope, filters, retry]);

  const loading = !data && failedKey !== key;
  const failed = !data && failedKey === key;
  const shown: Data = data ?? { key, items: [], nextCursor: null, total: 0, facets: initialFacets ?? { facets: [] } };

  const nextCursor = data?.nextCursor ?? null;
  const loadMore = useCallback(() => {
    if (!nextCursor || loadingMore) {
      return;
    }

    setLoadingMore(true);
    fetchProducts(apiQuery(scope, { ...filters, sort }, { limit: PAGE_SIZE, cursor: nextCursor }))
      .then((page) =>
        setPages((all) => {
          const current = all[key];
          return current ? { ...all, [key]: { ...current, items: [...current.items, ...page.items.filter((p) => !current.items.some((c) => c.id === p.id))], nextCursor: page.nextCursor } } : all;
        }),
      )
      .catch(() => undefined)
      .finally(() => setLoadingMore(false));
  }, [nextCursor, key, loadingMore, scope, filters, sort]);

  // Analytics: one view_item_list per filter and sort the shopper sees.
  useEffect(() => {
    if (data && trackedKey.current !== key) {
      trackedKey.current = key;
      analytics.viewItemList(`${pathname}?${key}`, data.items.map((c) => ({ item_id: c.id, item_name: c.title, price: rupees(c.priceMinor) })));
    }
  }, [data, key, pathname]);

  // Infinite scroll: load the next page when the end of the grid comes near. The button below stays as a fallback.
  useEffect(() => {
    const el = sentinel.current;
    if (!el || !nextCursor || typeof IntersectionObserver === "undefined") {
      return;
    }

    const observer = new IntersectionObserver((entries) => entries.some((e) => e.isIntersecting) && loadMore(), { rootMargin: "600px 0px" });
    observer.observe(el);
    return () => observer.disconnect();
  }, [nextCursor, loadMore]);

  const navigate = (next: Filters) => replaceUrl(filtersUrl(pathname, next, defaultSort, keep));
  const count = activeFilterCount(filters);
  const sortLabel = SORTS.find((s) => s.key === sort)?.label ?? (sort === "relevance" ? "Relevance" : "");

  return (
    <div>
      <div className="sticky top-14 z-30 -mx-4 mb-4 flex border-y border-grey-200 bg-paper md:mx-0">
        <button type="button" onClick={() => setSheet("filter")} className="flex h-12 flex-1 items-center justify-center gap-2 text-sm font-semibold uppercase" aria-haspopup="dialog">
          Filter{count > 0 && <span className="flex h-5 min-w-5 items-center justify-center rounded-full bg-ink px-1 text-xs text-paper">{count}</span>}
        </button>
        <span className="w-px bg-grey-200" aria-hidden="true" />
        <button type="button" onClick={() => setSheet("sort")} className="flex h-12 flex-1 items-center justify-center gap-1 text-sm font-semibold uppercase" aria-haspopup="dialog">
          Sort<span className="font-normal text-grey-500 normal-case">: {sortLabel}</span>
        </button>
      </div>

      <p className="mb-3 text-sm text-grey-500" aria-live="polite">
        {loading ? "Updating…" : `${shown.total} ${shown.total === 1 ? "product" : "products"}`}
      </p>

      {failed && (
        <div className="flex flex-col items-start gap-3 py-10">
          <p>Products could not be loaded. Check your connection.</p>
          <Button variant="secondary" onClick={() => setRetry((n) => n + 1)}>
            Try again
          </Button>
        </div>
      )}

      {loading && <ProductGridSkeleton />}

      {!loading && !failed && shown.items.length === 0 && (
        <div className="flex flex-col items-start gap-3 py-10">
          {count > 0 ? (
            <>
              <p>No products match these filters.</p>
              <Button variant="secondary" onClick={() => navigate({ ...parseFilters(""), sort: filters.sort })}>
                Clear filters
              </Button>
            </>
          ) : (
            (empty ?? <p>Nothing here yet. New styles arrive every week.</p>)
          )}
        </div>
      )}

      {!loading && !failed && shown.items.length > 0 && (
        <>
          <h2 className="sr-only">Products</h2>
          <ul className="grid grid-cols-2 gap-x-2 gap-y-6 md:grid-cols-3 md:gap-x-4 lg:grid-cols-4">
            {shown.items.map((card, i) => (
              <li key={card.id}>
                <ProductCard
                  card={card}
                  priority={i < 4}
                  actions={
                    <>
                      <QuickAdd card={card} />
                      <WishlistButton productId={card.id} title={card.title} />
                    </>
                  }
                />
              </li>
            ))}
          </ul>
          <div ref={sentinel} className="flex flex-col items-center gap-3 py-8">
            <p className="text-sm text-grey-500">
              Showing {shown.items.length} of {shown.total}
            </p>
            {shown.nextCursor && (
              <Button variant="secondary" onClick={loadMore} busy={loadingMore}>
                Load more
              </Button>
            )}
          </div>
        </>
      )}

      <FilterSheet open={sheet === "filter"} onClose={() => setSheet(null)} scope={scope} applied={filters} facets={shown.facets} onApply={(next) => navigate({ ...next, sort: filters.sort })} />
      <SortSheet
        open={sheet === "sort"}
        onClose={() => setSheet(null)}
        current={sort}
        withRelevance={Boolean(scope.q)}
        onChoose={(next) => {
          navigate({ ...filters, sort: next });
          setSheet(null);
        }}
      />
    </div>
  );
}
