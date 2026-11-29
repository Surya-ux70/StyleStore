import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const cacheLife = vi.fn();
const cacheTag = vi.fn();
vi.mock("next/cache", () => ({ cacheLife: (...args: unknown[]) => cacheLife(...args), cacheTag: (...args: unknown[]) => cacheTag(...args) }));

const { getNavigation, getPage, getProduct, getListingInfo, getListingSlugsForBuild } = await import("./server");

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("server data", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    cacheLife.mockReset();
    cacheTag.mockReset();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    vi.stubEnv("API_INTERNAL_URL", "http://api:8080/");
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.unstubAllEnvs();
  });

  it("calls the API on the internal address, tags the entry and keeps it for hours", async () => {
    fetchMock.mockResolvedValue(json({ menu: [{ type: "category", slug: "shirts", name: "Shirts", href: "/collections/shirts", imageKey: null, children: [] }], offers: [] }));

    const navigation = await getNavigation();

    expect(fetchMock.mock.calls[0][0]).toBe("http://api:8080/api/v1/content/navigation");
    expect(navigation.menu[0].name).toBe("Shirts");
    expect(cacheTag).toHaveBeenCalledWith("navigation");
    expect(cacheLife).toHaveBeenCalledTimes(1);
    expect(cacheLife).toHaveBeenCalledWith("hours");
  });

  it("answers empty and keeps the failure for seconds when the API cannot be reached", async () => {
    fetchMock.mockRejectedValue(new TypeError("fetch failed"));

    expect(await getNavigation()).toEqual({ menu: [], offers: [] });
    expect(cacheLife).toHaveBeenCalledWith("seconds");
  });

  it("treats a server error like an outage, not like a missing page", async () => {
    fetchMock.mockResolvedValue(json({ code: "INTERNAL_ERROR" }, 500));

    const { product, reachable } = await getProduct("oxford-shirt");

    expect(product).toBeNull();
    expect(reachable).toBe(false);
    expect(cacheLife).toHaveBeenCalledWith("seconds");
  });

  it("caches a 404 as a real answer", async () => {
    fetchMock.mockResolvedValue(json({ code: "NOT_FOUND" }, 404));

    expect(await getListingInfo("nope")).toEqual({ info: null, reachable: true });
    expect(cacheLife).toHaveBeenCalledWith("hours");
  });

  it("tags a product with its id and the home page with home and catalog", async () => {
    fetchMock.mockResolvedValueOnce(json({ id: "p1", slug: "oxford-shirt" })).mockResolvedValueOnce(json({ key: "home", title: "Home", blocks: [] }));

    await getProduct("oxford-shirt");
    await getPage("home");

    expect(cacheTag).toHaveBeenCalledWith("product:p1");
    expect(cacheTag).toHaveBeenCalledWith("page:home", "home", "catalog");
    expect(fetchMock.mock.calls[1][0]).toBe("http://api:8080/api/v1/content/pages/home");
  });

  it("lists category and collection slugs from the menu for the build, nested ones too", async () => {
    fetchMock.mockResolvedValue(
      json({
        menu: [
          { type: "category", slug: "shirts", name: "Shirts", href: "", imageKey: null, children: [{ type: "category", slug: "linen", name: "Linen", href: "", imageKey: null, children: [] }] },
          { type: "link", slug: null, name: "Sale", href: "/collections/sale", imageKey: null, children: [] },
          { type: "collection", slug: "bestsellers", name: "Bestsellers", href: "", imageKey: null, children: [] },
        ],
        offers: [],
      }),
    );

    expect(await getListingSlugsForBuild()).toEqual(["shirts", "linen", "bestsellers"]);
  });
});
