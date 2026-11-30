import { api } from "@/lib/api";
import type { CardImage } from "./types";

export type PaymentMethod = "prepaid" | "cod";

export type CheckoutTotals = {
  mrpMinor: number;
  subtotalMinor: number;
  discountMinor: number;
  shippingMinor: number;
  codFeeMinor: number;
  taxMinor: number;
  totalMinor: number;
  couponCode: string | null;
};

export type RazorpayCheckout = {
  keyId: string;
  orderId: string;
  amountMinor: number;
  currency: string;
  name: string;
  prefill: { name: string | null; contact: string; email: string | null };
};

export type CheckoutSession = {
  sessionId: string;
  expiresAt: string;
  paymentMethod: PaymentMethod;
  totals: CheckoutTotals;
  lines: {
    variantId: string;
    productId: string;
    title: string;
    colour: string;
    size: string;
    quantity: number;
    unitPriceMinor: number;
    lineTotalMinor: number;
  }[];
  etaFrom: string | null;
  etaTo: string | null;
  requiresConfirmation: boolean;
  razorpay: RazorpayCheckout | null;
};

export type PaymentProof = {
  razorpayOrderId: string;
  razorpayPaymentId: string;
  razorpaySignature: string;
};

export type ConfirmAnswer = { orderNumber: string | null; status: string };

export type OrderDetail = {
  number: string;
  status: string;
  paymentMethod: PaymentMethod;
  placedAt: string;
  couponCode: string | null;
  totals: {
    subtotalMinor: number;
    discountMinor: number;
    shippingMinor: number;
    codFeeMinor: number;
    taxMinor: number;
    totalMinor: number;
  };
  items: {
    productId: string;
    slug: string | null;
    title: string;
    colour: string;
    size: string;
    sku: string;
    quantity: number;
    unitPriceMinor: number;
    discountMinor: number;
    lineTotalMinor: number;
    image: CardImage | null;
  }[];
  address: {
    name: string;
    phone: string;
    line1: string;
    line2: string | null;
    landmark: string | null;
    city: string;
    stateCode: string;
    state: string;
    pincode: string;
  };
  timeline: { status: string; at: string }[];
};

/** The fake gateway's public key (Development without Razorpay keys): checkout then plays the payment itself. */
export const FAKE_KEY_ID = "rzp_test_fake";

/** A new Idempotency-Key (LLD section 7). Keep it for retries of the same request; make a new one when the request changes. */
export const newKey = () => crypto.randomUUID();

export const startCheckout = (
  body: {
    addressId: string;
    paymentMethod: PaymentMethod;
    expectedTotalMinor?: number;
  },
  key: string,
) =>
  api<CheckoutSession>("/api/v1/checkout/sessions", {
    method: "POST",
    body,
    headers: { "Idempotency-Key": key },
  });

export const confirmCheckout = (
  sessionId: string,
  body: PaymentProof | Record<string, never>,
  key: string,
) =>
  api<ConfirmAnswer>(`/api/v1/checkout/sessions/${sessionId}/confirm`, {
    method: "POST",
    body,
    headers: { "Idempotency-Key": key },
  });

export const fetchOrder = (number: string) =>
  api<OrderDetail>(`/api/v1/account/orders/${encodeURIComponent(number)}`);

export const confirmCodOrder = (number: string) =>
  api<{ number: string; status: string }>(
    `/api/v1/account/orders/${encodeURIComponent(number)}/confirm`,
    { method: "POST" },
  );

/** Development only: plays the Razorpay widget against the fake gateway. */
export const fakePay = (orderId: string, succeed: boolean) =>
  api<{
    razorpayOrderId: string;
    razorpayPaymentId: string;
    razorpaySignature: string | null;
  }>("/api/v1/dev/payments/pay", {
    method: "POST",
    body: { orderId, succeed },
  });

/** Status words for shoppers. */
export const ORDER_STATUS_TEXT: Record<string, string> = {
  awaiting_confirmation: "Waiting for your confirmation",
  confirmed: "Confirmed",
  packed: "Packed",
  shipped: "Shipped",
  out_for_delivery: "Out for delivery",
  delivered: "Delivered",
  cancelled: "Cancelled",
  completed: "Completed",
};
