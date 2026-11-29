import type { Metadata } from "next";
import { WishlistPage } from "@/components/store/WishlistPage";

// Personal: rendered in the browser and never indexed (LLD section 2).
export const metadata: Metadata = { title: "Wishlist", robots: { index: false, follow: false } };

export default function AccountWishlistPage() {
  return <WishlistPage />;
}
