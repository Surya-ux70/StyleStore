import { api } from "@/lib/api";
import type { CardImage } from "./types";

/** Problems the API reports on a bag line; such lines are left out of the totals and block checkout. */
export type LineProblem = "unavailable" | "sold_out" | "only_left";

export type CartLine = {
  lineId: string;
  variantId: string;
  productId: string;
  slug: string;
  title: string;
  colour: string;
  size: string;
  sku: string;
  quantity: number;
  unitPriceMinor: number;
  compareAtMinor: number | null;
  lineTotalMinor: number;
  image: CardImage | null;
  stock: "in_stock" | "low" | "out";
  left: number | null;
  maxQuantity: number;
  problem: LineProblem | null;
  sizes: { variantId: string; size: string; stock: "in_stock" | "low" | "out" }[];
};

export type CartTotals = {
  mrpMinor: number;
  saleDiscountMinor: number;
  couponDiscountMinor: number;
  subtotalMinor: number;
  shippingMinor: number;
  totalMinor: number;
  savingsMinor: number;
};

export type Cart = {
  lines: CartLine[];
  itemCount: number;
  coupon: { code: string; description: string; discountMinor: number; freeShipping: boolean; error: string | null } | null;
  totals: CartTotals;
  freeShipping: { thresholdMinor: number; remainingMinor: number } | null;
  canCheckout: boolean;
};

export const EMPTY_CART: Cart = {
  lines: [],
  itemCount: 0,
  coupon: null,
  totals: { mrpMinor: 0, saleDiscountMinor: 0, couponDiscountMinor: 0, subtotalMinor: 0, shippingMinor: 0, totalMinor: 0, savingsMinor: 0 },
  freeShipping: null,
  canCheckout: false,
};

/** Most units of one item the API allows. */
export const MAX_QUANTITY = 10;

export const fetchCart = () => api<Cart>("/api/v1/cart");

export const addCartItem = (variantId: string, quantity = 1) => api<Cart>("/api/v1/cart/items", { method: "POST", body: { variantId, quantity } });

export const updateCartItem = (lineId: string, change: { quantity?: number; variantId?: string }) =>
  api<Cart>(`/api/v1/cart/items/${lineId}`, { method: "PATCH", body: change });

export const removeCartItem = (lineId: string) => api<Cart>(`/api/v1/cart/items/${lineId}`, { method: "DELETE" });

export const applyCoupon = (code: string) => api<Cart>("/api/v1/cart/coupon", { method: "POST", body: { code } });

export const removeCoupon = () => api<Cart>("/api/v1/cart/coupon", { method: "DELETE" });

/** What to tell the shopper about a line with a problem. */
export function problemText(line: Pick<CartLine, "problem" | "left">): string | null {
  switch (line.problem) {
    case "sold_out":
      return "Sold out. Remove it to continue.";
    case "only_left":
      return `Only ${line.left ?? 0} left. Lower the quantity to continue.`;
    case "unavailable":
      return "No longer available. Remove it to continue.";
    default:
      return null;
  }
}

/** The free-delivery bar: how full it is (0–1) and what it says; null when there is no threshold or the bag is empty. */
export function freeShippingProgress(cart: Pick<Cart, "freeShipping" | "lines" | "totals">): { ratio: number; done: boolean } | null {
  if (!cart.freeShipping || cart.lines.length === 0) return null;
  const { thresholdMinor, remainingMinor } = cart.freeShipping;
  return { ratio: thresholdMinor > 0 ? Math.min(1, (thresholdMinor - remainingMinor) / thresholdMinor) : 1, done: remainingMinor === 0 };
}
