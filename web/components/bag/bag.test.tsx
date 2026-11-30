import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { EMPTY_CART, freeShippingProgress, problemText, type Cart, type CartLine } from "@/lib/store/cart";
import { StoreProviders } from "../store/StoreProviders";
import { BagPage } from "./BagPage";

vi.mock("next/navigation", () => ({ usePathname: () => "/bag", useRouter: () => ({ push: vi.fn(), replace: vi.fn() }) }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const line = (extra: Partial<CartLine> = {}): CartLine => ({
  lineId: "l1",
  variantId: "v-m",
  productId: "p1",
  slug: "oxford-shirt",
  title: "Oxford Shirt",
  colour: "Navy",
  size: "M",
  sku: "OX-N-M",
  quantity: 1,
  unitPriceMinor: 99900,
  compareAtMinor: 129900,
  lineTotalMinor: 99900,
  image: null,
  stock: "in_stock",
  left: null,
  maxQuantity: 5,
  problem: null,
  sizes: [
    { variantId: "v-m", size: "M", stock: "in_stock" },
    { variantId: "v-l", size: "L", stock: "in_stock" },
    { variantId: "v-xl", size: "XL", stock: "out" },
  ],
  ...extra,
});

const bag = (lines: CartLine[], extra: Partial<Cart> = {}): Cart => {
  const subtotal = lines.reduce((s, l) => s + l.unitPriceMinor * l.quantity, 0);
  const mrp = lines.reduce((s, l) => s + (l.compareAtMinor ?? l.unitPriceMinor) * l.quantity, 0);
  return {
    ...EMPTY_CART,
    lines,
    itemCount: lines.reduce((s, l) => s + l.quantity, 0),
    totals: { mrpMinor: mrp, saleDiscountMinor: mrp - subtotal, couponDiscountMinor: 0, subtotalMinor: subtotal, shippingMinor: subtotal >= 99900 ? 0 : 7900, totalMinor: subtotal + (subtotal >= 99900 ? 0 : 7900), savingsMinor: mrp - subtotal },
    freeShipping: { thresholdMinor: 99900, remainingMinor: Math.max(0, 99900 - subtotal) },
    canCheckout: lines.length > 0 && lines.every((l) => !l.problem),
    ...extra,
  };
};

describe("bag helpers", () => {
  it("explains line problems", () => {
    expect(problemText({ problem: "sold_out", left: null })).toBe("Sold out. Remove it to continue.");
    expect(problemText({ problem: "only_left", left: 2 })).toBe("Only 2 left. Lower the quantity to continue.");
    expect(problemText({ problem: null, left: null })).toBeNull();
  });

  it("fills the free-delivery bar by how much is in the bag", () => {
    expect(freeShippingProgress(bag([line({ unitPriceMinor: 49950, compareAtMinor: null })]))).toEqual({ ratio: 0.5, done: false });
    expect(freeShippingProgress(bag([line()]))?.done).toBe(true);
    expect(freeShippingProgress(bag([]))).toBeNull();
  });
});

describe("bag page", () => {
  const fetchMock = vi.fn();
  let current: Cart;

  const serve = (extra?: (url: string, init?: RequestInit) => Response | undefined) =>
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me") return json({ code: "UNAUTHENTICATED" }, 401);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      const answer = extra?.(url, init);
      if (answer) return answer;
      if (url === "/api/v1/cart") return json(current);
      throw new Error(`${init?.method ?? "GET"} ${url}`);
    });
  const sent = (method: string, url: string) => fetchMock.mock.calls.filter(([u, i]) => u === url && i?.method === method).map(([, i]) => JSON.parse(String(i.body ?? "null")));

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  const renderBag = () =>
    render(
      <StoreProviders>
        <BagPage />
      </StoreProviders>,
    );

  it("shows an empty bag with a way back to shopping", async () => {
    current = bag([]);
    serve();
    renderBag();
    expect(await screen.findByText("Your bag is empty")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Shop new arrivals" })).toHaveAttribute("href", "/new");
  });

  it("lists lines with the price breakdown, the free-delivery bar and a checkout link", async () => {
    current = bag([line({ unitPriceMinor: 59900, compareAtMinor: 79900 })]);
    serve();
    renderBag();

    expect(await screen.findByRole("link", { name: "Oxford Shirt" })).toHaveAttribute("href", "/products/oxford-shirt");
    expect(screen.getByText(/more for free delivery/)).toHaveTextContent("Add ₹400 more for free delivery");
    const summary = screen.getByText("MRP", { selector: "dt" }).closest("dl")!;
    expect(within(summary).getByText("₹799")).toBeInTheDocument();
    expect(within(summary).getByText("−₹200")).toBeInTheDocument();
    expect(within(summary).getByText("₹79")).toBeInTheDocument();
    expect(within(summary).getByText("₹678")).toBeInTheDocument();
    expect(within(summary).getByText("You save ₹200 on this order")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Checkout/ })).toHaveAttribute("href", "/checkout");
  });

  it("changes quantity at once, keeps the server's answer, and rolls back when the server refuses", async () => {
    current = bag([line()]);
    serve((url, init) => {
      if (url === "/api/v1/cart/items/l1" && init?.method === "PATCH") {
        const { quantity } = JSON.parse(String(init.body));
        return quantity > 2 ? json({ code: "OUT_OF_STOCK", title: "Only 2 left in this size", status: 409, available: 2 }, 409) : json(bag([line({ quantity })]));
      }
      return undefined;
    });
    renderBag();

    const stepper = await screen.findByRole("group", { name: "Quantity of Oxford Shirt" });
    await userEvent.click(within(stepper).getByRole("button", { name: "One more" }));
    await waitFor(() => expect(stepper).toHaveTextContent("2"));
    await userEvent.click(within(stepper).getByRole("button", { name: "One more" }));
    expect(await screen.findByText("Only 2 left in this size")).toBeInTheDocument();
    await waitFor(() => expect(stepper).toHaveTextContent("2"));
    expect(sent("PATCH", "/api/v1/cart/items/l1")).toEqual([{ quantity: 2 }, { quantity: 3 }]);
  });

  it("changes the size, removes a line and blocks checkout while a line has a problem", async () => {
    current = bag([line(), line({ lineId: "l2", variantId: "v-s", size: "S", productId: "p2", title: "Linen Shirt", slug: "linen-shirt", problem: "sold_out", stock: "out", sizes: [] })]);
    serve((url, init) => {
      if (url === "/api/v1/cart/items/l1" && init?.method === "PATCH") return json(bag([line({ variantId: "v-l", size: "L" }), current.lines[1]]));
      if (url === "/api/v1/cart/items/l2" && init?.method === "DELETE") return json(bag([line({ variantId: "v-l", size: "L" })]));
      return undefined;
    });
    renderBag();

    expect(await screen.findByText("Sold out. Remove it to continue.")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Checkout/ })).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByRole("option", { name: "Size XL (sold out)" })).toBeDisabled();

    await userEvent.selectOptions(screen.getByLabelText("Size of Oxford Shirt"), "v-l");
    expect(sent("PATCH", "/api/v1/cart/items/l1")).toEqual([{ variantId: "v-l" }]);
    await userEvent.click(screen.getByRole("button", { name: "Remove Linen Shirt from your bag" }));
    await waitFor(() => expect(screen.queryByText("Linen Shirt")).not.toBeInTheDocument());
    expect(screen.getByRole("link", { name: /Checkout/ })).toHaveAttribute("aria-disabled", "false");
  });

  it("applies a coupon, shows why one was refused, and removes it", async () => {
    current = bag([line()]);
    const withCoupon = bag([line()], {
      coupon: { code: "SAVE10", description: "10% off", discountMinor: 9990, freeShipping: false, error: null },
      totals: { ...bag([line()]).totals, couponDiscountMinor: 9990, totalMinor: 89910, savingsMinor: 39990 },
    });
    serve((url, init) => {
      if (url === "/api/v1/cart/coupon" && init?.method === "POST")
        return JSON.parse(String(init.body)).code === "SAVE10" ? json(withCoupon) : json({ code: "COUPON_INVALID", title: "This code has expired", status: 400 }, 400);
      if (url === "/api/v1/cart/coupon" && init?.method === "DELETE") return json(current);
      return undefined;
    });
    renderBag();

    const field = await screen.findByLabelText("Coupon code");
    await userEvent.type(field, "old");
    await userEvent.click(screen.getByRole("button", { name: "Apply" }));
    expect(await screen.findByText("This code has expired")).toBeInTheDocument();
    expect(field).toHaveValue("OLD");

    await userEvent.clear(field);
    await userEvent.type(field, "save10");
    await userEvent.click(screen.getByRole("button", { name: "Apply" }));
    expect(await screen.findByText("Coupon SAVE10")).toBeInTheDocument();
    expect(screen.getByText("−₹99.90")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Remove code SAVE10" }));
    expect(await screen.findByLabelText("Coupon code")).toBeInTheDocument();
  });
});
