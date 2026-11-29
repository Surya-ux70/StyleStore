"use client";

import { HeartIcon } from "./icons";
import { useWishlist } from "./WishlistProvider";

/** The heart on product cards and the product page. Its pressed state says whether the product is saved. */
export function WishlistButton({ productId, title, variant = "card" }: { productId: string; title: string; variant?: "card" | "page" }) {
  const { has, toggle } = useWishlist();
  const saved = has(productId);
  return (
    <button
      type="button"
      onClick={() => toggle(productId)}
      aria-pressed={saved}
      aria-label={saved ? `Remove ${title} from wishlist` : `Save ${title} to wishlist`}
      className={variant === "card" ? "absolute top-1 right-1 flex h-10 w-10 items-center justify-center text-ink" : "flex h-11 w-11 shrink-0 items-center justify-center border border-grey-200 text-ink hover:border-ink"}
    >
      <HeartIcon className={`h-5 w-5 ${saved ? "text-sale" : ""}`} filled={saved} />
    </button>
  );
}
