"use client";

import Link from "next/link";
import { useState } from "react";
import { formatIndianMobile } from "@/lib/phone";
import { useCustomer } from "./CustomerProvider";
import { LazyLoginSheet } from "./LazyLoginSheet";

/** Top-bar account control: "Sign in" opens the login sheet; when signed in, a small menu with the number and "Sign out". */
export function AccountMenu() {
  const { customer, setCustomer, signOut } = useCustomer();
  const [sheetOpen, setSheetOpen] = useState(false);
  const [menuOpen, setMenuOpen] = useState(false);

  if (customer === undefined) {
    return <span className="inline-block h-5 w-16 animate-pulse rounded bg-line" aria-hidden="true" />;
  }

  if (!customer) {
    return (
      <>
        <button type="button" onClick={() => setSheetOpen(true)} className="text-sm font-semibold">
          Sign in
        </button>
        <LazyLoginSheet open={sheetOpen} onClose={() => setSheetOpen(false)} onSignedIn={setCustomer} />
      </>
    );
  }

  return (
    <div className="relative">
      <button type="button" aria-haspopup="menu" aria-expanded={menuOpen} onClick={() => setMenuOpen((open) => !open)} className="text-sm font-semibold">
        {customer.name ?? "Account"}
      </button>
      {menuOpen && (
        <div role="menu" className="absolute right-0 z-40 mt-2 w-56 rounded-md border border-line bg-background p-2 shadow-lg">
          <p className="px-2 py-1 text-xs text-muted">Signed in as {formatIndianMobile(customer.phone)}</p>
          <Link href="/account/wishlist" role="menuitem" onClick={() => setMenuOpen(false)} className="block rounded px-2 py-2 text-sm hover:bg-line">
            Wishlist
          </Link>
          <Link href="/account/addresses" role="menuitem" onClick={() => setMenuOpen(false)} className="block rounded px-2 py-2 text-sm hover:bg-line">
            Addresses
          </Link>
          <button
            type="button"
            role="menuitem"
            onClick={async () => {
              setMenuOpen(false);
              await signOut();
            }}
            className="w-full rounded px-2 py-2 text-left text-sm hover:bg-line"
          >
            Sign out
          </button>
        </div>
      )}
    </div>
  );
}
