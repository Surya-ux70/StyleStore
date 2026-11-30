import type { Metadata } from "next";
import { BagPage } from "@/components/bag/BagPage";

// Personal: rendered in the browser and never indexed (LLD section 2).
export const metadata: Metadata = { title: "Your bag", robots: { index: false, follow: false } };

export default function Bag() {
  return <BagPage />;
}
