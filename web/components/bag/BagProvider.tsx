"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";
import { ApiError } from "@/lib/api";
import { addCartItem, applyCoupon, EMPTY_CART, fetchCart, removeCartItem, removeCoupon, updateCartItem, type Cart } from "@/lib/store/cart";
import { useCustomer } from "../store/CustomerProvider";
import { useToast } from "../ui/Toast";

type BagState = {
  /** null until the first answer from GET /cart. */
  cart: Cart | null;
  /** Items in the bag (0 while loading). */
  count: number;
  drawerOpen: boolean;
  setDrawerOpen: (open: boolean) => void;
  /** Adds and opens the drawer. Resolves false (after telling the shopper why) when it could not be added. */
  add: (variantId: string, quantity?: number, options?: { openDrawer?: boolean }) => Promise<boolean>;
  setQuantity: (lineId: string, quantity: number) => Promise<void>;
  changeSize: (lineId: string, variantId: string) => Promise<void>;
  remove: (lineId: string) => Promise<void>;
  /** Resolves with the error message to show next to the field, or null when the code was applied. */
  applyCode: (code: string) => Promise<string | null>;
  removeCode: () => Promise<void>;
  reload: () => Promise<void>;
};

const BagContext = createContext<BagState | null>(null);

const message = (error: unknown, fallback: string) => (error instanceof ApiError ? error.problem.title : fallback);

/**
 * The bag for the whole store (LLD section 4: it lives on the server; the ss_cart cookie holds a guest's bag). Every change
 * answers with the whole bag, so the drawer, the page and the count always show what the server worked out. Quantity
 * changes update the screen at once and roll back if the server refuses.
 */
export function BagProvider({ children }: { children: React.ReactNode }) {
  const { customer } = useCustomer();
  const toast = useToast();
  const [cart, setCart] = useState<Cart | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const cartRef = useRef<Cart | null>(null);

  const apply = useCallback((next: Cart) => {
    cartRef.current = next;
    setCart(next);
  }, []);

  const reload = useCallback(async () => {
    try {
      apply(await fetchCart());
    } catch {
      apply(cartRef.current ?? EMPTY_CART);
    }
  }, [apply]);

  // Load once the shopper is known, and again after signing in or out (the guest bag joins the customer's bag at sign-in).
  const who = customer === undefined ? undefined : (customer?.id ?? "guest");
  useEffect(() => {
    if (who === undefined) return;
    let active = true;
    fetchCart().then(
      (next) => active && apply(next),
      () => active && apply(cartRef.current ?? EMPTY_CART),
    );
    return () => {
      active = false;
    };
  }, [who, apply]);

  const add = useCallback<BagState["add"]>(
    async (variantId, quantity = 1, options) => {
      try {
        apply(await addCartItem(variantId, quantity));
        if (options?.openDrawer !== false) setDrawerOpen(true);
        return true;
      } catch (error) {
        toast.show(message(error, "Could not add to the bag. Try again."), "error");
        return false;
      }
    },
    [apply, toast],
  );

  const change = useCallback(
    async (lineId: string, body: { quantity?: number; variantId?: string }) => {
      const before = cartRef.current;
      if (before && body.quantity !== undefined) {
        // Optimistic: the stepper moves at once; the server's bag replaces this a moment later.
        apply({ ...before, lines: before.lines.map((l) => (l.lineId === lineId ? { ...l, quantity: body.quantity!, lineTotalMinor: l.unitPriceMinor * body.quantity! } : l)) });
      }

      try {
        apply(await updateCartItem(lineId, body));
      } catch (error) {
        if (before) apply(before);
        toast.show(message(error, "Could not update the bag. Try again."), "error");
      }
    },
    [apply, toast],
  );

  const remove = useCallback(
    async (lineId: string) => {
      const before = cartRef.current;
      if (before) apply({ ...before, lines: before.lines.filter((l) => l.lineId !== lineId) });
      try {
        apply(await removeCartItem(lineId));
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          await reload();
          return;
        }

        if (before) apply(before);
        toast.show(message(error, "Could not remove it. Try again."), "error");
      }
    },
    [apply, reload, toast],
  );

  const applyCode = useCallback(
    async (code: string) => {
      try {
        apply(await applyCoupon(code));
        return null;
      } catch (error) {
        return message(error, "That code could not be applied.");
      }
    },
    [apply],
  );

  const removeCode = useCallback(async () => {
    try {
      apply(await removeCoupon());
    } catch (error) {
      toast.show(message(error, "Could not remove the code."), "error");
    }
  }, [apply, toast]);

  const value = useMemo<BagState>(
    () => ({
      cart,
      count: cart?.itemCount ?? 0,
      drawerOpen,
      setDrawerOpen,
      add,
      setQuantity: (lineId, quantity) => change(lineId, { quantity }),
      changeSize: (lineId, variantId) => change(lineId, { variantId }),
      remove,
      applyCode,
      removeCode,
      reload,
    }),
    [cart, drawerOpen, add, change, remove, applyCode, removeCode, reload],
  );

  return <BagContext.Provider value={value}>{children}</BagContext.Provider>;
}

export function useBag(): BagState {
  const state = useContext(BagContext);
  if (!state) {
    throw new Error("useBag must be used inside <BagProvider>.");
  }

  return state;
}
