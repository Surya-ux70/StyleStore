import type { Metadata } from "next";
import { OrderSuccess } from "@/components/checkout/OrderSuccess";

// Personal: rendered in the browser and never indexed (LLD section 2).
export const metadata: Metadata = { title: "Order placed", robots: { index: false, follow: false } };

export default function CheckoutSuccess() {
  return <OrderSuccess />;
}
