import type { Metadata } from "next";
import { AddressesPage } from "@/components/account/AddressesPage";

// Personal: rendered in the browser and never indexed (LLD section 2).
export const metadata: Metadata = { title: "Addresses", robots: { index: false, follow: false } };

export default function AccountAddressesPage() {
  return <AddressesPage />;
}
