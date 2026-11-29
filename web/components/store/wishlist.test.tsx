import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import type { ProductCard } from "@/lib/store/types";
import { NotifyMe } from "../product/NotifyMe";
import { StoreProviders } from "./StoreProviders";
import { WishlistButton } from "./WishlistButton";
import { WishlistPage } from "./WishlistPage";

vi.mock("next/navigation", () => ({ usePathname: () => "/", useRouter: () => ({ push: vi.fn(), replace: vi.fn() }) }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const asha = { id: "c1", phone: "+919876543210", name: "Asha", email: "asha@example.com", savedSizes: {} };

const card = (id: string, title: string): ProductCard => ({ id, slug: title.toLowerCase().replace(/ /g, "-"), title, priceMinor: 99900, compareAtMinor: null, image: null, hoverImage: null, colours: [] });

type Handler = (url: string, init?: RequestInit) => Response | Promise<Response>;

describe("wishlist", () => {
  const fetchMock = vi.fn();
  const serve = (me: typeof asha | null, handler: Handler = () => json({ code: "NOT_FOUND" }, 404)) =>
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me" && (!init?.method || init.method === "GET")) return me ? json(me) : json({ code: "UNAUTHENTICATED" }, 401);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      return handler(url, init);
    });
  const sent = (method: string, url: string) => fetchMock.mock.calls.filter(([u, i]) => u === url && i?.method === method);

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("asks a guest to sign in before saving", async () => {
    serve(null);
    render(
      <StoreProviders>
        <WishlistButton productId="p1" title="Oxford Shirt" />
      </StoreProviders>,
    );
    await userEvent.click(screen.getByRole("button", { name: "Save Oxford Shirt to wishlist" }));
    expect(await screen.findByRole("dialog", { name: /Sign in to save your wishlist/ })).toBeInTheDocument();
  });

  it("shows saved products as filled hearts and saves or removes with a confirmation", async () => {
    serve(asha, (url, init) => {
      if (url === "/api/v1/account/wishlist" && init?.method === "GET") return json({ items: [{ productId: "p1", addedAt: "", product: null }] });
      if (url === "/api/v1/account/wishlist" && init?.method === "POST") return json({ productId: "p2" }, 201);
      if (url === "/api/v1/account/wishlist/p1" && init?.method === "DELETE") return new Response(null, { status: 204 });
      throw new Error(url);
    });
    render(
      <StoreProviders>
        <WishlistButton productId="p1" title="Oxford Shirt" />
        <WishlistButton productId="p2" title="Linen Shirt" />
      </StoreProviders>,
    );

    const saved = await screen.findByRole("button", { name: "Remove Oxford Shirt from wishlist" });
    expect(saved).toHaveAttribute("aria-pressed", "true");

    await userEvent.click(screen.getByRole("button", { name: "Save Linen Shirt to wishlist" }));
    expect(screen.getByRole("button", { name: "Remove Linen Shirt from wishlist" })).toHaveAttribute("aria-pressed", "true");
    expect(await screen.findByText("Saved to your wishlist.")).toBeInTheDocument();
    expect(JSON.parse(String(sent("POST", "/api/v1/account/wishlist")[0][1]!.body))).toEqual({ productId: "p2" });
    expect((sent("POST", "/api/v1/account/wishlist")[0][1]!.headers as Record<string, string>)["X-CSRF-Token"]).toBe("csrf");

    await userEvent.click(saved);
    expect(await screen.findByText("Removed from your wishlist.")).toBeInTheDocument();
    expect(sent("DELETE", "/api/v1/account/wishlist/p1")).toHaveLength(1);
  });

  it("puts the heart back when saving fails", async () => {
    serve(asha, (url, init) => {
      if (url === "/api/v1/account/wishlist" && init?.method === "GET") return json({ items: [] });
      return json({ code: "INTERNAL_ERROR", title: "Oops" }, 500);
    });
    render(
      <StoreProviders>
        <WishlistButton productId="p2" title="Linen Shirt" />
      </StoreProviders>,
    );
    await waitFor(() => expect(sent("GET", "/api/v1/account/wishlist")).toHaveLength(1));
    await userEvent.click(screen.getByRole("button", { name: "Save Linen Shirt to wishlist" }));
    expect(await screen.findByText("Your wishlist could not be updated. Try again.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save Linen Shirt to wishlist" })).toHaveAttribute("aria-pressed", "false");
  });

  it("lists saved products on the wishlist page and takes one off when its heart is tapped", async () => {
    serve(asha, (url, init) => {
      if (url === "/api/v1/account/wishlist" && init?.method === "GET")
        return json({ items: [{ productId: "p1", addedAt: "", product: card("p1", "Oxford Shirt") }, { productId: "gone", addedAt: "", product: null }] });
      if (init?.method === "DELETE") return new Response(null, { status: 204 });
      throw new Error(url);
    });
    render(
      <StoreProviders>
        <WishlistPage />
      </StoreProviders>,
    );

    expect(await screen.findByRole("link", { name: /Oxford Shirt/ })).toHaveAttribute("href", "/products/oxford-shirt");
    expect(screen.getByText("No longer available")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Remove Oxford Shirt from wishlist" }));
    expect(screen.queryByRole("link", { name: /Oxford Shirt/ })).not.toBeInTheDocument();
  });

  it("asks a guest to sign in on the wishlist page", async () => {
    serve(null);
    render(
      <StoreProviders>
        <WishlistPage />
      </StoreProviders>,
    );
    expect(await screen.findByText("Login to see your wishlist")).toBeInTheDocument();
  });
});

describe("NotifyMe", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("sets the alert for a shopper with an email and says where it will go", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/account/stock-alerts" && init?.method === "POST") return json({ variantId: "v1" }, 201);
      return json({ items: [] });
    });
    render(
      <StoreProviders>
        <NotifyMe variantId="v1" size="M" />
      </StoreProviders>,
    );

    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/me")).toBe(true));
    await userEvent.click(await screen.findByRole("button", { name: "Notify me when size M is back" }));
    expect(await screen.findByText("Done. We will email you at asha@example.com when size M is back.")).toBeInTheDocument();
  });

  it("asks for an email first when the profile has none, then sets the alert", async () => {
    let alerts = 0;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me" && init?.method === "PATCH") return json({ ...asha, email: JSON.parse(String(init.body)).email });
      if (url === "/api/v1/me") return json({ ...asha, email: null });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/account/stock-alerts") {
        alerts++;
        return alerts === 1 ? json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { email: ["Add your email so we can tell you when it is back."] } }, 400) : json({ variantId: "v1" }, 201);
      }
      return json({ items: [] });
    });
    render(
      <StoreProviders>
        <NotifyMe variantId="v1" size="L" />
      </StoreProviders>,
    );

    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/me")).toBe(true));
    await userEvent.click(screen.getByRole("button", { name: "Notify me when size L is back" }));
    await userEvent.type(await screen.findByLabelText("Where should we email you when size L is back?"), "ravi@example.com");
    await userEvent.click(screen.getByRole("button", { name: "Notify me" }));

    expect(await screen.findByText("Done. We will email you at ravi@example.com when size L is back.")).toBeInTheDocument();
    expect(alerts).toBe(2);
  });

  it("sends a guest to sign in first", async () => {
    fetchMock.mockImplementation(async (url: string) => (url === "/api/v1/me" ? json({ code: "UNAUTHENTICATED" }, 401) : json({})));
    render(
      <StoreProviders>
        <NotifyMe variantId="v1" size="S" />
      </StoreProviders>,
    );
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/me")).toBe(true));
    await userEvent.click(screen.getByRole("button", { name: "Notify me when size S is back" }));
    const sheet = await screen.findByRole("dialog", { name: /Sign in to get a back-in-stock alert/ });
    expect(within(sheet).getByRole("textbox")).toBeInTheDocument();
  });
});
