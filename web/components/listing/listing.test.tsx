import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { EMPTY_CART } from "@/lib/store/cart";
import type {
  FacetResult,
  ProductCard as Card,
  ProductPage,
} from "@/lib/store/types";
import { StoreProviders } from "../store/StoreProviders";
import { ListingView } from "./ListingView";

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });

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
    {
      key: "size",
      values: [
        { value: "M", label: "M", count: 12 },
        { value: "L", label: "L", count: 9 },
      ],
    },
    { key: "colour", values: [{ value: "navy", label: "Navy", count: 4 }] },
    { key: "fit", values: [] },
  ],
};

const initial: ProductPage = {
  items: [card(1), card(2)],
  nextCursor: "c1",
  total: 30,
};

function renderListing() {
  return render(
    <StoreProviders>
      <ListingView
        scope={{ category: "shirts" }}
        initial={initial}
        initialFacets={facets}
        pathname="/collections/shirts"
      />
    </StoreProviders>,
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

  // The shopper is signed out: /api/v1/me answers 401 whatever the test serves.
  // The bag loads its (empty) contents on every page; those calls are left out of calls().
  const route = (
    handler: (url: string, init?: RequestInit) => Promise<Response>,
  ) =>
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      url === "/api/v1/me"
        ? json({ code: "UNAUTHENTICATED" }, 401)
        : url === "/api/v1/cart"
          ? json(EMPTY_CART)
          : url === "/api/v1/auth/csrf"
            ? json({ token: "csrf" })
            : handler(url, init),
    );
  const calls = () =>
    fetchMock.mock.calls
      .map(([url]) => String(url))
      .filter((u) => u !== "/api/v1/me" && u !== "/api/v1/cart");

  it("shows the server's first page without fetching anything", () => {
    route(async () => json({}));
    renderListing();
    expect(screen.getByRole("link", { name: /Shirt 1/ })).toHaveAttribute(
      "href",
      "/products/shirt-1",
    );
    expect(screen.getByText("30 products")).toBeInTheDocument();
    expect(calls()).toEqual([]);
  });

  it("filters by size M, keeps it when the sort changes, and keeps the URL shareable", async () => {
    route(async (url: string) => {
      if (url.includes("limit=1&") || url.endsWith("limit=1"))
        return json({ items: [card(9)], nextCursor: null, total: 12 });
      if (url.startsWith("/api/v1/catalog/facets")) return json(facets);
      if (url.includes("sort=price_asc"))
        return json({ items: [card(5), card(6)], nextCursor: null, total: 12 });
      return json({ items: [card(6), card(5)], nextCursor: null, total: 12 });
    });
    renderListing();

    await userEvent.click(screen.getByRole("button", { name: "Filter" }));
    const sheet = screen.getByRole("dialog", { name: "Filters" });
    await userEvent.click(
      within(sheet).getByRole("button", { name: "M (12)" }),
    );
    await userEvent.click(
      await within(sheet).findByRole("button", { name: "Show 12 products" }),
    );

    expect(window.location.pathname + window.location.search).toBe(
      "/collections/shirts?size=M",
    );
    expect(
      await screen.findByRole("link", { name: /Shirt 6/ }),
    ).toBeInTheDocument();
    expect(calls()).toContain(
      "/api/v1/catalog/products?category=shirts&size=M&sort=newest&limit=24",
    );
    expect(screen.getByRole("button", { name: /Filter/ })).toHaveTextContent(
      "1",
    );

    await userEvent.click(screen.getByRole("button", { name: /Sort/ }));
    await userEvent.click(
      screen.getByRole("radio", { name: "Price: low to high" }),
    );

    expect(window.location.search).toBe("?size=M&sort=price_asc");
    await waitFor(() =>
      expect(calls()).toContain(
        "/api/v1/catalog/products?category=shirts&size=M&sort=price_asc&limit=24",
      ),
    );
    expect(
      await screen.findByRole("link", { name: /Shirt 5/ }),
    ).toBeInTheDocument();
  });

  it("applies filters from a shared link once the page has loaded", async () => {
    window.history.replaceState(
      null,
      "",
      "/collections/shirts?colour=navy&sort=price_desc",
    );
    route(async (url: string) =>
      url.startsWith("/api/v1/catalog/facets")
        ? json(facets)
        : json({ items: [card(7)], nextCursor: null, total: 1 }),
    );
    renderListing();

    expect(
      await screen.findByRole("link", { name: /Shirt 7/ }),
    ).toBeInTheDocument();
    expect(calls()).toContain(
      "/api/v1/catalog/products?category=shirts&colour=navy&sort=price_desc&limit=24",
    );
    expect(screen.getByText("1 product")).toBeInTheDocument();
  });

  it("loads the next page with the cursor and appends it", async () => {
    route(async () => json({ items: [card(3)], nextCursor: null, total: 30 }));
    renderListing();

    await userEvent.click(screen.getByRole("button", { name: "Load more" }));

    expect(
      await screen.findByRole("link", { name: /Shirt 3/ }),
    ).toBeInTheDocument();
    expect(calls()[0]).toBe(
      "/api/v1/catalog/products?category=shirts&sort=newest&limit=24&cursor=c1",
    );
    expect(
      screen.getAllByRole("listitem").filter((li) => li.querySelector("h3")),
    ).toHaveLength(3);
    expect(
      screen.queryByRole("button", { name: "Load more" }),
    ).not.toBeInTheDocument();
  });

  it("offers to clear filters when nothing matches, and a retry when loading fails", async () => {
    window.history.replaceState(null, "", "/collections/shirts?size=XXL");
    route(async (url: string) =>
      url.startsWith("/api/v1/catalog/facets")
        ? json(facets)
        : json({ items: [], nextCursor: null, total: 0 }),
    );
    renderListing();

    await userEvent.click(
      await screen.findByRole("button", { name: "Clear filters" }),
    );
    expect(window.location.search).toBe("");
    expect(screen.getByRole("link", { name: /Shirt 1/ })).toBeInTheDocument(); // back to the first page, already loaded

    route(async () => {
      throw new TypeError("offline");
    });
    await userEvent.click(screen.getByRole("button", { name: /Sort/ }));
    await userEvent.click(screen.getByRole("radio", { name: "Popular" }));
    expect(
      await screen.findByRole("button", { name: "Try again" }),
    ).toBeInTheDocument();
  });

  it("opens quick add, loads sizes and adds the chosen size to the bag", async () => {
    route(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/cart/items" && init?.method === "POST")
        return json({ ...EMPTY_CART, itemCount: 1 });
      if (url === "/api/v1/catalog/products/shirt-1")
        return json({
          id: "p1",
          slug: "shirt-1",
          title: "Shirt 1",
          colours: [{ id: "c1", name: "Navy", swatchHex: "#000080" }],
          sizes: ["M", "L"],
          variants: [
            { id: "v1", colourId: "c1", size: "M" },
            { id: "v2", colourId: "c1", size: "L" },
          ],
          media: [],
        });
      if (url === "/api/v1/catalog/products/p1/availability")
        return json({
          variants: [
            {
              variantId: "v1",
              colourId: "c1",
              size: "M",
              priceMinor: 89900,
              compareAtMinor: 99900,
              stock: "low",
              left: 2,
            },
            {
              variantId: "v2",
              colourId: "c1",
              size: "L",
              priceMinor: 99900,
              compareAtMinor: null,
              stock: "out",
              left: null,
            },
          ],
        });
      throw new Error(url);
    });
    renderListing();

    await userEvent.click(
      screen.getByRole("button", { name: "Quick add Shirt 1" }),
    );
    const sheet = screen.getByRole("dialog", { name: "Choose your size" });
    await userEvent.click(
      await within(sheet).findByRole("button", { name: "L sold out" }),
    );
    expect(
      within(sheet).getByRole("button", {
        name: "Notify me when size L is back",
      }),
    ).toBeInTheDocument();

    await userEvent.click(
      within(sheet).getByRole("button", { name: "M only 2 left" }),
    );
    expect(within(sheet).getByText("10% off")).toBeInTheDocument(); // live price of size M
    await userEvent.click(
      within(sheet).getByRole("button", { name: "Add to bag" }),
    );
    await waitFor(() =>
      expect(
        screen.queryByRole("dialog", { name: "Choose your size" }),
      ).not.toBeInTheDocument(),
    );
    expect(
      JSON.parse(
        fetchMock.mock.calls.find(
          ([u, i]) => u === "/api/v1/cart/items" && i?.method === "POST",
        )![1].body,
      ),
    ).toEqual({ variantId: "v1", quantity: 1 });
  });
});

describe("listing analytics", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string) =>
      url === "/api/v1/me"
        ? json({ code: "UNAUTHENTICATED" }, 401)
        : url.startsWith("/api/v1/catalog/facets")
          ? json(facets)
          : json({ items: [card(8)], nextCursor: null, total: 1 }),
    );
    vi.stubGlobal("fetch", fetchMock);
    window.history.replaceState(null, "", "/collections/shirts");
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    delete window.gtag;
  });

  it("sends one view_item_list for the first page and one per new sort or filter", async () => {
    const gtag = vi.fn();
    window.gtag = gtag;
    renderListing();
    expect(gtag).toHaveBeenCalledTimes(1);
    expect(gtag.mock.calls[0][1]).toBe("view_item_list");
    expect(
      gtag.mock.calls[0][2].items.map((i: { item_id: string }) => i.item_id),
    ).toEqual(["p1", "p2"]);

    await userEvent.click(screen.getByRole("button", { name: /Sort/ }));
    await userEvent.click(screen.getByRole("radio", { name: "Popular" }));
    await screen.findByRole("link", { name: /Shirt 8/ });
    expect(gtag).toHaveBeenCalledTimes(2);
    expect(gtag.mock.calls[1][2].item_list_id).toContain("sort=popular");
  });
});
