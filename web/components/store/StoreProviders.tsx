"use client";

import { BagProvider } from "../bag/BagProvider";
import { ToastProvider } from "../ui/Toast";
import { CustomerProvider } from "./CustomerProvider";
import { ShellProvider } from "./ShellProvider";
import { WishlistProvider } from "./WishlistProvider";

/** The store's client-side context in one wrapper (the layout nests the same providers); used by tests and stories. */
export function StoreProviders({ children }: { children: React.ReactNode }) {
  return (
    <CustomerProvider>
      <ToastProvider>
        <WishlistProvider>
          <BagProvider>
            <ShellProvider>{children}</ShellProvider>
          </BagProvider>
        </WishlistProvider>
      </ToastProvider>
    </CustomerProvider>
  );
}
