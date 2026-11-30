import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import type { Address } from "@/lib/store/addresses";
import { EMPTY_CART, type Cart } from "@/lib/store/cart";
import type { CheckoutSession, OrderDetail } from "@/lib/store/checkout";
import { StoreProviders } from "../store/StoreProviders";
import { CheckoutPage } from "./CheckoutPage";
import { OrderSuccess } from "./OrderSuccess";

const push = vi.fn();
vi.mock("next/navigation", () => ({ usePathname: () => "/checkout", useRouter: () => ({ push, replace: vi.fn() }) }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const asha = { id: "c1", phone: "+919876543210", name: "Asha", email: "asha@example.com", savedSizes: {} };
const home: Address = { id: "a1", name: "Asha Rao", phone: "9876543210", line1: "12 3rd Cross", line2: null, landmark: null, city: "Bengaluru", stateCode: "KA", state: "Karnataka", pincode: "560038", isDefault: true };

const cart: Cart = {
  ...EMPTY_CART,
  itemCount: 1,
  canCheckout: true,
  lines: [
    {
      lineId: "l1", variantId: "v1", productId: "p1", slug: "oxford-shirt", title: "Oxford Shirt", colour: "Navy", size: "M", sku: "OX-N-M", quantity: 1, unitPriceMinor: 129900,
      compareAtMinor: null, lineTotalMinor: 129900, image: null, stock: "in_stock", left: null, maxQuantity: 5, problem: null, sizes: [],
    },
  ],
  totals: { mrpMinor: 129900, saleDiscountMinor: 0, couponDiscountMinor: 0, subtotalMinor: 129900, shippingMinor: 0, totalMinor: 129900, savingsMinor: 0 },
  freeShipping: { thresholdMinor: 99900, remainingMinor: 0 },
};

const session = (method: "prepaid" | "cod", keyId = "rzp_test_real", codFee = 0): CheckoutSession => ({
  sessionId: "s1",
  expiresAt: "2026-11-30T12:15:00Z",
  paymentMethod: method,
  totals: { mrpMinor: 129900, subtotalMinor: 129900, discountMinor: 0, shippingMinor: 0, codFeeMinor: codFee, taxMinor: 6186, totalMinor: 129900 + codFee, couponCode: null },
  lines: [{ variantId: "v1", productId: "p1", title: "Oxford Shirt", colour: "Navy", size: "M", quantity: 1, unitPriceMinor: 129900, lineTotalMinor: 129900 }],
  etaFrom: "2026-12-02",
  etaTo: "2026-12-04",
  requiresConfirmation: false,
  razorpay: method === "prepaid" ? { keyId, orderId: "order_1", amountMinor: 129900, currency: "INR", name: "StyleStore", prefill: { name: "Asha", contact: "+919876543210", email: null } } : null,
});

type Handler = (url: string, init?: RequestInit) => Response | undefined;

describe("checkout page", () => {
  const fetchMock = vi.fn();
  const serve = (handler: Handler) =>
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/cart") return json(cart);
      if (url === "/api/v1/account/addresses") return json({ items: [home] });
      if (url.startsWith("/api/v1/shipping/serviceability")) return json({ pincode: "560038", serviceable: true, cod: true, etaFrom: "2026-12-02", etaTo: "2026-12-04", city: "Bengaluru", state: "Karnataka", stateCode: "KA" });
      const answer = handler(url, init);
      if (answer) return answer;
      throw new Error(`${init?.method ?? "GET"} ${url}`);
    });
  const bodies = (url: string) => fetchMock.mock.calls.filter(([u, i]) => u === url && i?.method === "POST").map(([, i]) => ({ body: JSON.parse(String(i.body)), key: (i.headers as Record<string, string>)["Idempotency-Key"] }));

  beforeEach(() => {
    resetCsrfToken();
    push.mockReset();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    delete window.Razorpay;
  });

  const renderCheckout = () =>
    render(
      <StoreProviders>
        <CheckoutPage />
      </StoreProviders>,
    );

  it("shows the default address with its delivery estimate and pays online through Razorpay with the server's order", async () => {
    let options: { order_id: string; amount: number; handler: (r: Record<string, string>) => void } | null = null;
    window.Razorpay = vi.fn().mockImplementation(function (this: unknown, o) {
      options = o;
      return { on: vi.fn(), open: () => options!.handler({ razorpay_order_id: "order_1", razorpay_payment_id: "pay_1", razorpay_signature: "sig" }) };
    }) as unknown as typeof window.Razorpay;
    serve((url) => {
      if (url === "/api/v1/checkout/sessions") return json(session("prepaid"), 201);
      if (url === "/api/v1/checkout/sessions/s1/confirm") return json({ orderNumber: "SS-000123", status: "confirmed" });
      return undefined;
    });
    renderCheckout();

    expect(await screen.findByRole("radio", { name: /Asha Rao/ })).toBeChecked();
    expect(await screen.findByText(/Delivery by/)).toHaveTextContent("Delivery by Wed, 2 Dec – Fri, 4 Dec");
    expect(screen.getByRole("radio", { name: /Pay online/ })).toBeChecked();
    await userEvent.click(screen.getByRole("button", { name: "Pay ₹1,299" }));

    await waitFor(() => expect(push).toHaveBeenCalledWith("/checkout/success?order=SS-000123"));
    expect(options!.order_id).toBe("order_1");
    expect(options!.amount).toBe(129900);
    const [start] = bodies("/api/v1/checkout/sessions");
    expect(start.body).toEqual({ addressId: "a1", paymentMethod: "prepaid", expectedTotalMinor: 129900 });
    expect(start.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(bodies("/api/v1/checkout/sessions/s1/confirm")[0].body).toEqual({ razorpayOrderId: "order_1", razorpayPaymentId: "pay_1", razorpaySignature: "sig" });
  });

  it("without Razorpay keys plays the payment on a test screen", async () => {
    serve((url) => {
      if (url === "/api/v1/checkout/sessions") return json(session("prepaid", "rzp_test_fake"), 201);
      if (url === "/api/v1/dev/payments/pay") return json({ razorpayOrderId: "order_1", razorpayPaymentId: "pay_f", razorpaySignature: "sig_f" });
      if (url === "/api/v1/checkout/sessions/s1/confirm") return json({ orderNumber: "SS-000124", status: "confirmed" });
      return undefined;
    });
    renderCheckout();

    await userEvent.click(await screen.findByRole("button", { name: "Pay ₹1,299" }));
    const sheet = await screen.findByRole("dialog", { name: "Test payment" });
    await userEvent.click(within(sheet).getByRole("button", { name: "Pay (test)" }));
    await waitFor(() => expect(push).toHaveBeenCalledWith("/checkout/success?order=SS-000124"));
  });

  it("shows the COD fee before the shopper confirms a cash on delivery order", async () => {
    serve((url) => {
      if (url === "/api/v1/checkout/sessions") return json(session("cod", "", 4900), 201);
      if (url === "/api/v1/checkout/sessions/s1/confirm") return json({ orderNumber: "SS-000125", status: "confirmed" });
      return undefined;
    });
    renderCheckout();

    await userEvent.click(await screen.findByRole("radio", { name: /Cash on delivery/ }));
    expect(screen.getByText(/skip the COD fee/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Place order · ₹1,299" }));
    expect(await screen.findByText(/Total to pay on delivery/)).toHaveTextContent("₹1,348");
    expect(screen.getByText("Cash on delivery fee").nextSibling).toHaveTextContent("₹49");
    expect(bodies("/api/v1/checkout/sessions")[0].body).toEqual({ addressId: "a1", paymentMethod: "cod" });

    await userEvent.click(screen.getByRole("button", { name: "Confirm order" }));
    await waitFor(() => expect(push).toHaveBeenCalledWith("/checkout/success?order=SS-000125"));
    expect(bodies("/api/v1/checkout/sessions/s1/confirm")[0].body).toEqual({});
  });

  it("tells the shopper when the price changed or an item sold out, and points to the bag", async () => {
    serve((url) => {
      if (url === "/api/v1/checkout/sessions") return json({ code: "PRICE_CHANGED", title: "Your total is now ₹1,499. Please check and place the order again.", status: 409 }, 409);
      return undefined;
    });
    renderCheckout();

    await userEvent.click(await screen.findByRole("button", { name: "Pay ₹1,299" }));
    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Your total is now ₹1,499");
    expect(within(alert).getByRole("link", { name: "Review your bag" })).toHaveAttribute("href", "/bag");
    expect(push).not.toHaveBeenCalled();
  });

  it("blocks cash on delivery where the pincode has none and checkout where there is no delivery", async () => {
    serve(() => undefined);
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/cart") return json(cart);
      if (url === "/api/v1/account/addresses") return json({ items: [{ ...home, pincode: "900001" }] });
      if (url.startsWith("/api/v1/shipping/serviceability")) return json({ pincode: "900001", serviceable: false, cod: false, etaFrom: null, etaTo: null, city: null, state: null, stateCode: null });
      throw new Error(url);
    });
    renderCheckout();

    expect(await screen.findByText("We don't deliver to 900001 yet. Choose another address.")).toBeInTheDocument();
    expect(screen.getByRole("radio", { name: /Cash on delivery/ })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Pay ₹1,299" })).toBeDisabled();
  });
});

describe("order success page", () => {
  const fetchMock = vi.fn();
  const order: OrderDetail = {
    number: "SS-000123",
    status: "awaiting_confirmation",
    paymentMethod: "cod",
    placedAt: "2026-11-30T10:00:00Z",
    couponCode: null,
    totals: { subtotalMinor: 129900, discountMinor: 0, shippingMinor: 0, codFeeMinor: 4900, taxMinor: 6186, totalMinor: 134800 },
    items: [{ productId: "p1", slug: "oxford-shirt", title: "Oxford Shirt", colour: "Navy", size: "M", sku: "OX-N-M", quantity: 1, unitPriceMinor: 129900, discountMinor: 0, lineTotalMinor: 129900, image: null }],
    address: { name: "Asha Rao", phone: "+919876543210", line1: "12 3rd Cross", line2: null, landmark: null, city: "Bengaluru", stateCode: "KA", state: "Karnataka", pincode: "560038" },
    timeline: [{ status: "awaiting_confirmation", at: "2026-11-30T10:00:00Z" }],
  };

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    window.history.replaceState(null, "", "/checkout/success?order=SS-000123");
  });

  afterEach(() => vi.unstubAllGlobals());

  it("shows the order and lets the customer confirm a held COD order", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/cart") return json(EMPTY_CART);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/account/orders/SS-000123") return json(order);
      if (url === "/api/v1/account/orders/SS-000123/confirm") return json({ number: "SS-000123", status: "confirmed" });
      throw new Error(url);
    });
    render(
      <StoreProviders>
        <OrderSuccess />
      </StoreProviders>,
    );

    expect(await screen.findByRole("heading", { name: "Please confirm your order" })).toBeInTheDocument();
    expect(screen.getByText("SS-000123")).toBeInTheDocument();
    expect(screen.getByText("To pay on delivery").nextSibling).toHaveTextContent("₹1,348");
    expect(screen.getByRole("link", { name: "Oxford Shirt" })).toHaveAttribute("href", "/products/oxford-shirt");

    await userEvent.click(screen.getByRole("button", { name: "Confirm my order" }));
    expect(await screen.findByRole("heading", { name: "Your order is placed" })).toBeInTheDocument();
  });
});
