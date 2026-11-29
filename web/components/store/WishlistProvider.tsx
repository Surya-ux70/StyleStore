"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import { addToWishlist, fetchWishlist, removeFromWishlist } from "@/lib/store/client";
import { useToast } from "../ui/Toast";
import { useCustomer } from "./CustomerProvider";
import { LazyLoginSheet } from "./LazyLoginSheet";

type WishlistState = {
  /** True once the signed-in shopper's saved products are known (always true for guests). */
  ready: boolean;
  has: (productId: string) => boolean;
  /** Saves or removes a product; a guest is asked to sign in first and the product is saved straight after. */
  toggle: (productId: string) => void;
};

const WishlistContext = createContext<WishlistState | null>(null);

/** The hearts' state for the whole store: which products the signed-in shopper has saved (GET /account/wishlist). */
export function WishlistProvider({ children }: { children: React.ReactNode }) {
  const { customer, setCustomer } = useCustomer();
  const toast = useToast();
  const [saved, setSaved] = useState<{ customerId: string; ids: Set<string> } | null>(null);
  const [pending, setPending] = useState<string | null>(null);

  useEffect(() => {
    if (!customer) {
      return;
    }

    let active = true;
    fetchWishlist()
      .then((list) => active && setSaved({ customerId: customer.id, ids: new Set(list.items.map((i) => i.productId)) }))
      .catch(() => active && setSaved({ customerId: customer.id, ids: new Set() }));
    return () => {
      active = false;
    };
  }, [customer]);

  const ids = useMemo(() => (customer && saved?.customerId === customer.id ? saved.ids : null), [customer, saved]);

  const change = useCallback(
    (productId: string, add: boolean) => {
      const apply = (on: boolean) =>
        setSaved((current) => {
          if (!current) return current;
          const next = new Set(current.ids);
          if (on) next.add(productId);
          else next.delete(productId);
          return { ...current, ids: next };
        });

      apply(add); // optimistic: the heart changes at once
      (add ? addToWishlist(productId) : removeFromWishlist(productId))
        .then(() => toast.show(add ? "Saved to your wishlist." : "Removed from your wishlist."))
        .catch(() => {
          apply(!add);
          toast.show("Your wishlist could not be updated. Try again.", "error");
        });
    },
    [toast],
  );

  const toggle = useCallback(
    (productId: string) => {
      if (!customer) {
        setPending(productId);
        return;
      }

      change(productId, !(ids?.has(productId) ?? false));
    },
    [customer, ids, change],
  );

  const value = useMemo<WishlistState>(() => ({ ready: customer === null || ids !== null, has: (id) => ids?.has(id) ?? false, toggle }), [customer, ids, toggle]);

  return (
    <WishlistContext.Provider value={value}>
      {children}
      <LazyLoginSheet
        open={pending !== null}
        title="Sign in to save your wishlist"
        onClose={() => setPending(null)}
        onSignedIn={(signedIn) => {
          const productId = pending;
          setPending(null);
          setCustomer(signedIn);
          if (productId) {
            addToWishlist(productId)
              .then(() => {
                setSaved((current) => ({ customerId: signedIn.id, ids: new Set([...(current?.customerId === signedIn.id ? current.ids : []), productId]) }));
                toast.show("Saved to your wishlist.");
              })
              .catch(() => toast.show("Your wishlist could not be updated. Try again.", "error"));
          }
        }}
      />
    </WishlistContext.Provider>
  );
}

export function useWishlist(): WishlistState {
  const state = useContext(WishlistContext);
  if (!state) {
    throw new Error("useWishlist must be used inside <WishlistProvider>.");
  }

  return state;
}
