import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import type { FacetResult, ProductCard as Card, ProductPage } from "@/lib/store/types";
import { ToastProvider } from "../ui/Toast";
import { ListingView } from "./ListingView";

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const card = (n: number): Card => ({
  id: `p${n}`,
  slug: `shirt-${n}`,
  title: `Shirt ${n}`,
  priceMinor: 99900,
  compareAtMinor: null,
  image: null,
  hoverImage: null,
  colours: [],
});

const facets: FacetResult = {
  facets: [
    { key: "size", values: [{ value: "M", label: "M", count: 12 }, { value: "L", label: "L", count: 9 }] },
    { key: "colour", values: [{ value: "navy", label: "Navy", count: 4 }] },
    { key: "fit", values: [] },
  ],
};

const initial: ProductPage = { items: [card(1), card(2)], nextCursor: "c1", total: 30 };

function renderListing() {
  return render(
    <ToastProvider>
      <ListingView scope={{ category: "shirts" }} initial={initial} initialFacets={facets} pathname="/collections/shirts" />
    </ToastProvider>,
  );
}

describe("ListingView", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    window.history.replaceState(null, "", "/collections/shirts");
  });

  afterEach(() => vi.unstubAllGlobals());

  const calls = () => fetchMock.mock.calls.map(([url]) => String(url));

  it("shows the server's first page without fetching anything", () => {
    renderListing();
    expect(screen.getByRole("link", { name: /Shirt 1/ })).toHaveAttribute("href", "/products/shirt-1");
    expect(screen.getByText("30 products")).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("filters by size M, keeps it when the sort changes, and keeps the URL shareable", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("limit=1&") || url.endsWith("limit=1")) return json({ items: [card(9)], nextCursor: null, total: 12 });
      if (url.startsWith("/api/v1/catalog/facets")) return json(facets);
      if (url.includes("sort=price_asc")) return json({ items: [card(5), card(6)], nextCursor: null, total: 12 });
      return json({ items: [card(6), card(5)], nextCursor: null, total: 12 });
    });
    renderListing();

    await userEvent.click(screen.getByRole("button", { name: "Filter" }));
    const sheet = screen.getByRole("dialog", { name: "Filters" });
    await userEvent.click(within(sheet).getByRole("button", { name: "M, 12 products" }));
    await userEvent.click(await within(sheet).findByRole("button", { name: "Show 12 products" }));

    expect(window.location.pathname + window.location.search).toBe("/collections/shirts?size=M");
    expect(await screen.findByRole("link", { name: /Shirt 6/ })).toBeInTheDocument();
    expect(calls()).toContain("/api/v1/catalog/products?category=shirts&size=M&sort=newest&limit=24");
    expect(screen.getByRole("button", { name: /Filter/ })).toHaveTextContent("1");

    await userEvent.click(screen.getByRole("button", { name: /Sort/ }));
    await userEvent.click(screen.getByRole("radio", { name: "Price: low to high" }));

    expect(window.location.search).toBe("?size=M&sort=price_asc");
    await waitFor(() => expect(calls()).toContain("/api/v1/catalog/products?category=shirts&size=M&sort=price_asc&limit=24"));
    expect(await screen.findByRole("link", { name: /Shirt 5/ })).toBeInTheDocument();
  });

  it("applies filters from a shared link once the page has loaded", async () => {
    window.history.replaceState(null, "", "/collections/shirts?colour=navy&sort=price_desc");
    fetchMock.mockImplementation(async (url: string) => (url.startsWith("/api/v1/catalog/facets") ? json(facets) : json({ items: [card(7)], nextCursor: null, total: 1 })));
    renderListing();

    expect(await screen.findByRole("link", { name: /Shirt 7/ })).toBeInTheDocument();
    expect(calls()).toContain("/api/v1/catalog/products?category=shirts&colour=navy&sort=price_desc&limit=24");
    expect(screen.getByText("1 product")).toBeInTheDocument();
  });

  it("loads the next page with the cursor and appends it", async () => {
    fetchMock.mockResolvedValue(json({ items: [card(3)], nextCursor: null, total: 30 }));
    renderListing();

    await userEvent.click(screen.getByRole("button", { name: "Load more" }));

    expect(await screen.findByRole("link", { name: /Shirt 3/ })).toBeInTheDocument();
    expect(calls()[0]).toBe("/api/v1/catalog/products?category=shirts&sort=newest&limit=24&cursor=c1");
    expect(screen.getAllByRole("listitem").filter((li) => li.querySelector("h3"))).toHaveLength(3);
    expect(screen.queryByRole("button", { name: "Load more" })).not.toBeInTheDocument();
  });

  it("offers to clear filters when nothing matches, and a retry when loading fails", async () => {
    window.history.replaceState(null, "", "/collections/shirts?size=XXL");
    fetchMock.mockImplementation(async (url: string) => (url.startsWith("/api/v1/catalog/facets") ? json(facets) : json({ items: [], nextCursor: null, total: 0 })));
    renderListing();

    await userEvent.click(await screen.findByRole("button", { name: "Clear filters" }));
    expect(window.location.search).toBe("");
    expect(screen.getByRole("link", { name: /Shirt 1/ })).toBeInTheDocument(); // back to the first page, already loaded

    fetchMock.mockReset();
    fetchMock.mockRejectedValueOnce(new TypeError("offline")).mockRejectedValueOnce(new TypeError("offline"));
    await userEvent.click(screen.getByRole("button", { name: /Sort/ }));
    await userEvent.click(screen.getByRole("radio", { name: "Popular" }));
    expect(await screen.findByRole("button", { name: "Try again" })).toBeInTheDocument();
  });

  it("opens quick add, loads sizes and explains the bag opens soon", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/catalog/products/shirt-1")
        return json({ id: "p1", slug: "shirt-1", title: "Shirt 1", colours: [{ id: "c1", name: "Navy", swatchHex: "#000080" }], sizes: ["M", "L"], variants: [{ id: "v1", colourId: "c1", size: "M" }, { id: "v2", colourId: "c1", size: "L" }], media: [] });
      if (url === "/api/v1/catalog/products/p1/availability")
        return json({ variants: [{ variantId: "v1", colourId: "c1", size: "M", priceMinor: 89900, compareAtMinor: 99900, stock: "low", left: 2 }, { variantId: "v2", colourId: "c1", size: "L", priceMinor: 99900, compareAtMinor: null, stock: "out", left: null }] });
      throw new Error(url);
    });
    renderListing();

    await userEvent.click(screen.getByRole("button", { name: "Quick add Shirt 1" }));
    const sheet = screen.getByRole("dialog", { name: "Choose your size" });
    await userEvent.click(await within(sheet).findByRole("button", { name: "L, sold out" }));
    expect(within(sheet).getByRole("button", { name: "Sold out" })).toBeDisabled();

    await userEvent.click(within(sheet).getByRole("button", { name: "M, only 2 left" }));
    expect(within(sheet).getByText("10% off")).toBeInTheDocument(); // live price of size M
    await userEvent.click(within(sheet).getByRole("button", { name: "Add to bag" }));
    expect(await screen.findByText(/bag and checkout open soon/i)).toBeInTheDocument();
  });
});
