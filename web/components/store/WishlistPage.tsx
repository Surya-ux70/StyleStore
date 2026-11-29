"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { fetchWishlist } from "@/lib/store/client";
import type { Wishlist } from "@/lib/store/types";
import { ProductCard } from "../listing/ProductCard";
import { buttonClasses } from "../ui/Button";
import { ProductGridSkeleton } from "../ui/Skeleton";
import { useCustomer } from "./CustomerProvider";
import { LoginToContinue } from "./LoginToContinue";
import { WishlistButton } from "./WishlistButton";
import { useWishlist } from "./WishlistProvider";

/** The signed-in shopper's saved products (LLD: /account/wishlist, browser-rendered). Removing a heart takes it off the page. */
export function WishlistPage() {
  return (
    <div className="mx-auto max-w-store px-4 py-6 md:px-6">
      <h1 className="mb-6 font-display text-[1.75rem] font-bold uppercase">Wishlist</h1>
      <LoginToContinue reason="to see your wishlist">
        <SavedProducts />
      </LoginToContinue>
    </div>
  );
}

function SavedProducts() {
  const { customer } = useCustomer();
  const { has, ready } = useWishlist();
  const [list, setList] = useState<Wishlist | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let active = true;
    fetchWishlist()
      .then((data) => active && setList(data))
      .catch(() => active && setFailed(true));
    return () => {
      active = false;
    };
  }, [customer?.id]);

  if (failed) {
    return <p>Your wishlist could not be loaded. Please try again.</p>;
  }

  if (!list || !ready) {
    return <ProductGridSkeleton count={4} label="Loading your wishlist" />;
  }

  // Entries un-hearted on this page disappear straight away.
  const items = list.items.filter((i) => has(i.productId));
  if (items.length === 0) {
    return (
      <div className="flex flex-col items-start gap-4">
        <p>Nothing saved yet. Tap the heart on anything you like and it will wait for you here.</p>
        <Link href="/new" className={buttonClasses("primary")}>
          See new arrivals
        </Link>
      </div>
    );
  }

  return (
    <ul className="grid grid-cols-2 gap-x-2 gap-y-6 md:grid-cols-3 md:gap-x-4 lg:grid-cols-4">
      {items.map((item) => (
        <li key={item.productId}>
          {item.product ? (
            <ProductCard card={item.product} actions={<WishlistButton productId={item.productId} title={item.product.title} />} />
          ) : (
            <div className="relative flex aspect-[4/5] flex-col items-center justify-center gap-2 bg-grey-50 p-4 text-center text-sm text-grey-500">
              <p>No longer available</p>
              <WishlistButton productId={item.productId} title="this product" />
            </div>
          )}
        </li>
      ))}
    </ul>
  );
}
