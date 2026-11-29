import { describe, expect, it } from "vitest";
import { activeFilterCount, apiQuery, EMPTY_FILTERS, filtersUrl, parseFilters, sameFilters, toggle } from "./filters";

describe("parseFilters", () => {
  it("reads repeated, bracketed and comma-separated values and normalises their case", () => {
    const filters = parseFilters("size=m&size[]=L&colour=Navy,black&fit=Slim&priceMin=100000&priceMax=199900&sort=price_asc");
    expect(filters).toEqual({ sizes: ["M", "L"], colours: ["navy", "black"], fits: ["slim"], priceMin: 100000, priceMax: 199900, sort: "price_asc" });
  });

  it("ignores what it does not understand", () => {
    expect(parseFilters("sort=cheapest&priceMin=abc&size=&utm_source=x")).toEqual(EMPTY_FILTERS);
  });

  it("swaps a reversed price range instead of failing", () => {
    const filters = parseFilters("priceMin=300000&priceMax=100000");
    expect([filters.priceMin, filters.priceMax]).toEqual([100000, 300000]);
  });
});

describe("filtersUrl", () => {
  it("writes values in a fixed order so the same choice is always the same link", () => {
    const a = filtersUrl("/collections/shirts", { ...EMPTY_FILTERS, sizes: ["L", "M"], colours: ["navy"], sort: "price_asc" });
    const b = filtersUrl("/collections/shirts", { ...EMPTY_FILTERS, colours: ["navy"], sizes: ["M", "L"], sort: "price_asc" });
    expect(a).toBe("/collections/shirts?size=L&size=M&colour=navy&sort=price_asc");
    expect(a).toBe(b);
  });

  it("leaves out the default sort and gives a bare path when nothing is chosen", () => {
    expect(filtersUrl("/collections/shirts", { ...EMPTY_FILTERS, sort: "newest" })).toBe("/collections/shirts");
    expect(filtersUrl("/search", { ...EMPTY_FILTERS, sort: "relevance" }, "relevance", { q: "linen" })).toBe("/search?q=linen");
  });

  it("keeps the filter when the sort changes, and round-trips through parseFilters", () => {
    const sized = { ...EMPTY_FILTERS, sizes: ["M"] };
    const sorted = { ...sized, sort: "price_desc" as const };
    const url = filtersUrl("/collections/shirts", sorted);
    expect(url).toBe("/collections/shirts?size=M&sort=price_desc");
    expect(parseFilters(url.split("?")[1])).toEqual(sorted);
  });
});

describe("apiQuery", () => {
  it("adds the scope, page size and cursor for products, and drops sort and paging for facets", () => {
    const filters = { ...EMPTY_FILTERS, sizes: ["M"], sort: "popular" as const };
    expect(apiQuery({ category: "shirts" }, filters, { limit: 24, cursor: "abc" })).toBe("category=shirts&size=M&sort=popular&limit=24&cursor=abc");
    expect(apiQuery({ collection: "new-arrivals" }, filters, { forFacets: true })).toBe("collection=new-arrivals&size=M");
    expect(apiQuery({ q: "oxford shirt" }, EMPTY_FILTERS)).toBe("q=oxford+shirt");
  });
});

describe("helpers", () => {
  it("counts chosen filters (a price range counts once) and toggles values", () => {
    expect(activeFilterCount({ ...EMPTY_FILTERS, sizes: ["M", "L"], priceMin: 1, priceMax: 2, sort: "popular" })).toBe(3);
    expect(toggle(["M"], "L")).toEqual(["M", "L"]);
    expect(toggle(["M", "L"], "M")).toEqual(["L"]);
  });

  it("compares filter sets regardless of order", () => {
    expect(sameFilters({ ...EMPTY_FILTERS, sizes: ["M", "L"] }, { ...EMPTY_FILTERS, sizes: ["L", "M"] })).toBe(true);
    expect(sameFilters({ ...EMPTY_FILTERS, sort: "popular" }, EMPTY_FILTERS)).toBe(false);
  });
});
