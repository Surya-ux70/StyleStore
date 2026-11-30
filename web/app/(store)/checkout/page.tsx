import type { Metadata } from "next";
import { CheckoutPage } from "@/components/checkout/CheckoutPage";

// Personal: rendered in the browser and never indexed (LLD section 2).
export const metadata: Metadata = { title: "Checkout", robots: { index: false, follow: false } };

export default function Checkout() {
  return <CheckoutPage />;
}
