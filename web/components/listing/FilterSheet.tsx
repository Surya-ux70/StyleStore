"use client";

import { useEffect, useState } from "react";
import { fetchFacets, fetchProducts } from "@/lib/store/client";
import { apiQuery, EMPTY_FILTERS, PRICE_BANDS, toggle, type Filters, type ListingScope } from "@/lib/store/filters";
import type { Facet, FacetResult } from "@/lib/store/types";
import { Button } from "../ui/Button";
import { Chip } from "../ui/Chip";
import { Sheet } from "../ui/Sheet";

type Props = {
  open: boolean;
  onClose: () => void;
  scope: ListingScope;
  applied: Filters;
  facets: FacetResult;
  onApply: (filters: Filters) => void;
};

const TITLES: Record<Facet["key"], string> = { size: "Size", colour: "Colour", fit: "Fit" };

/**
 * The filter sheet (LLD page anatomy): size, colour and fit chips with counts, price bands, and Clear / Apply. While the
 * shopper picks, the result count and the other filters' counts update (debounced) for the choice so far.
 */
export function FilterSheet(props: Props) {
  // Mounted only while open, so each opening starts from the filters that are applied now.
  return props.open ? <OpenFilterSheet {...props} /> : null;
}

function OpenFilterSheet({ onClose, scope, applied, facets, onApply }: Props) {
  const [draft, setDraft] = useState<Filters>(applied);
  const [live, setLive] = useState<{ query: string; total: number; facets: FacetResult } | null>(null);
  const query = apiQuery(scope, draft, { forFacets: true });

  useEffect(() => {
    const controller = new AbortController();
    const timer = setTimeout(() => {
      Promise.all([fetchProducts(`${query}${query ? "&" : ""}limit=1`, controller.signal), fetchFacets(query, controller.signal)])
        .then(([page, next]) => setLive({ query, total: page.total, facets: next }))
        .catch(() => undefined);
    }, 250);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [query]);

  const current = live?.query === query ? live : null;
  const shown = current?.facets ?? facets;
  const set = (change: Partial<Filters>) => setDraft((d) => ({ ...d, ...change }));
  const band = PRICE_BANDS.findIndex((b) => b.min === draft.priceMin && b.max === draft.priceMax);

  return (
    <Sheet
      open
      onClose={onClose}
      title="Filters"
      footer={
        <div className="flex gap-3">
          <Button variant="secondary" className="flex-1" onClick={() => setDraft({ ...EMPTY_FILTERS, sort: draft.sort })}>
            Clear
          </Button>
          <Button
            className="flex-1"
            onClick={() => {
              onApply(draft);
              onClose();
            }}
          >
            {current ? `Show ${current.total} ${current.total === 1 ? "product" : "products"}` : "Show results"}
          </Button>
        </div>
      }
    >
      <div className="flex flex-col gap-6">
        {shown.facets.map((facet) => {
          const chosen = facet.key === "size" ? draft.sizes : facet.key === "colour" ? draft.colours : draft.fits;
          // Keep chosen values even when their count fell to zero, so they can be unticked.
          const values = facet.values.filter((v) => v.count > 0 || chosen.includes(v.value));
          for (const value of chosen) {
            if (!values.some((v) => v.value === value)) values.push({ value, label: value, count: 0 });
          }

          if (values.length === 0) {
            return null;
          }

          const pick = (value: string) => set(facet.key === "size" ? { sizes: toggle(draft.sizes, value) } : facet.key === "colour" ? { colours: toggle(draft.colours, value) } : { fits: toggle(draft.fits, value) });
          return (
            <fieldset key={facet.key}>
              <legend className="mb-2 text-sm font-semibold uppercase">{TITLES[facet.key]}</legend>
              <div className="flex flex-wrap gap-2">
                {values.map((v) => (
                  <Chip key={v.value} label={`${v.label} (${v.count})`} aria-label={`${v.label}, ${v.count} products`} selected={chosen.includes(v.value)} onClick={() => pick(v.value)} />
                ))}
              </div>
            </fieldset>
          );
        })}
        <fieldset>
          <legend className="mb-2 text-sm font-semibold uppercase">Price</legend>
          <div className="flex flex-wrap gap-2">
            {PRICE_BANDS.map((b, i) => (
              <Chip key={b.label} label={b.label} selected={band === i} onClick={() => set(band === i ? { priceMin: null, priceMax: null } : { priceMin: b.min, priceMax: b.max })} />
            ))}
          </div>
        </fieldset>
      </div>
    </Sheet>
  );
}
