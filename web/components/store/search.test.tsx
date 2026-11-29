import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { addRecent, clearRecent, MAX_RECENT, readRecent, removeRecent } from "@/lib/store/recent";
import type { MenuItem } from "@/lib/store/types";
import { SearchResults } from "../listing/SearchResults";
import { SearchOverlay } from "./SearchOverlay";
import { ShellProvider, useShell } from "./ShellProvider";
import { StoreProviders } from "./StoreProviders";

const push = vi.fn();
let searchParams = new URLSearchParams();
vi.mock("next/navigation", () => ({ useRouter: () => ({ push, replace: vi.fn() }), useSearchParams: () => searchParams, usePathname: () => "/search" }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const menu: MenuItem[] = [
  { type: "category", slug: "shirts", name: "Shirts", href: "/collections/shirts", imageKey: null, children: [] },
  { type: "category", slug: "jeans", name: "Jeans", href: "/collections/jeans", imageKey: null, children: [] },
];

describe("recent searches", () => {
  beforeEach(() => window.localStorage.clear());

  it("keeps the newest first, without case-insensitive duplicates, up to the limit", () => {
    addRecent("linen");
    addRecent("  oxford   shirt ");
    addRecent("LINEN");
    expect(readRecent()).toEqual(["LINEN", "oxford shirt"]);
    for (let i = 0; i < 12; i++) addRecent(`q${i}`);
    expect(readRecent()).toHaveLength(MAX_RECENT);
    expect(removeRecent("q11")).not.toContain("q11");
    expect(clearRecent()).toEqual([]);
  });

  it("survives broken storage", () => {
    window.localStorage.setItem("ss_recent_searches", "{not json");
    expect(readRecent()).toEqual([]);
  });
});

describe("SearchOverlay", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    window.localStorage.clear();
    push.mockReset();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  function Opener() {
    const { setSearchOpen } = useShell();
    return (
      <button type="button" onClick={() => setSearchOpen(true)}>
        Search
      </button>
    );
  }

  const renderOverlay = () =>
    render(
      <ShellProvider>
        <Opener />
        <SearchOverlay menu={menu} />
      </ShellProvider>,
    );

  it("shows recent searches and popular categories, then suggestions as the shopper types", async () => {
    addRecent("linen");
    fetchMock.mockResolvedValue(json({ products: [{ id: "p1", slug: "oxford-shirt", title: "Oxford Shirt", priceMinor: 129900, image: null }], categories: [{ slug: "shirts", name: "Shirts" }] }));
    renderOverlay();

    await userEvent.click(screen.getByRole("button", { name: "Search" }));
    const sheet = await screen.findByRole("dialog", { name: "Search" });
    expect(within(sheet).getByRole("searchbox", { name: "Search products" })).toHaveFocus();
    expect(within(sheet).getByRole("button", { name: "linen" })).toBeInTheDocument();
    expect(within(sheet).getByRole("link", { name: "Jeans" })).toHaveAttribute("href", "/collections/jeans");

    await userEvent.type(within(sheet).getByRole("searchbox"), "oxf");
    expect(await within(sheet).findByRole("link", { name: /Oxford Shirt/ })).toHaveAttribute("href", "/products/oxford-shirt");
    expect(fetchMock.mock.calls.at(-1)![0]).toBe("/api/v1/search/suggest?q=oxf");
    expect(within(sheet).getByRole("link", { name: "Shirts" })).toHaveAttribute("href", "/collections/shirts");
  });

  it("goes to the results page on Enter and remembers the search", async () => {
    renderOverlay();
    await userEvent.click(screen.getByRole("button", { name: "Search" }));
    await userEvent.type(await screen.findByRole("searchbox"), "denim jacket{enter}");

    expect(push).toHaveBeenCalledWith("/search?q=denim%20jacket");
    expect(readRecent()).toEqual(["denim jacket"]);
    expect(screen.queryByRole("dialog", { name: "Search" })).not.toBeInTheDocument();
  });

  it("does not ask for suggestions for a single letter", async () => {
    renderOverlay();
    await userEvent.click(screen.getByRole("button", { name: "Search" }));
    await userEvent.type(await screen.findByRole("searchbox"), "o");
    await new Promise((r) => setTimeout(r, 300));
    expect(fetchMock).not.toHaveBeenCalled();
  });
});

describe("SearchResults", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    window.history.replaceState(null, "", "/search?q=linen");
  });

  afterEach(() => vi.unstubAllGlobals());

  it("lists matches sorted by relevance with the listing's filters", async () => {
    searchParams = new URLSearchParams("q=linen");
    fetchMock.mockImplementation(async (url: string) =>
      url === "/api/v1/me" ? json({ code: "UNAUTHENTICATED" }, 401) : url.startsWith("/api/v1/catalog/facets") ? json({ facets: [] }) : json({ items: [{ id: "p1", slug: "linen-shirt", title: "Linen Shirt", priceMinor: 149900, compareAtMinor: null, image: null, hoverImage: null, colours: [] }], nextCursor: null, total: 1 }),
    );
    render(
      <StoreProviders>
        <SearchResults popular={menu} />
      </StoreProviders>,
    );

    expect(screen.getByRole("heading", { name: "Results for “linen”" })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: /Linen Shirt/ })).toBeInTheDocument();
    expect(fetchMock.mock.calls.map(([u]) => u)).toContain("/api/v1/catalog/products?q=linen&sort=relevance&limit=24");
  });

  it("suggests popular categories when nothing matches", async () => {
    searchParams = new URLSearchParams("q=zzzz");
    window.history.replaceState(null, "", "/search?q=zzzz");
    fetchMock.mockImplementation(async (url: string) =>
      url === "/api/v1/me" ? json({ code: "UNAUTHENTICATED" }, 401) : url.startsWith("/api/v1/catalog/facets") ? json({ facets: [] }) : json({ items: [], nextCursor: null, total: 0 }),
    );
    render(
      <StoreProviders>
        <SearchResults popular={menu} />
      </StoreProviders>,
    );

    expect(await screen.findByText(/No results for “zzzz”/)).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole("link", { name: "Shirts" })).toHaveAttribute("href", "/collections/shirts"));
  });
});
