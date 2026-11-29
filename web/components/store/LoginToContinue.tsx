"use client";

import { useState } from "react";
import { useCustomer } from "./CustomerProvider";
import { LazyLoginSheet } from "./LazyLoginSheet";

/**
 * Shows its children only to a signed-in shopper; everyone else sees "Login to continue" with the sign-in sheet.
 * Checkout (M5) wraps its form in this.
 */
export function LoginToContinue({ children, reason = "to continue" }: { children: React.ReactNode; reason?: string }) {
  const { customer, setCustomer } = useCustomer();
  const [open, setOpen] = useState(false);

  if (customer === undefined) {
    return <p className="text-sm text-muted">Loading…</p>;
  }

  if (customer) {
    return <>{children}</>;
  }

  return (
    <div className="flex flex-col items-start gap-3 rounded-md border border-line p-4">
      <p className="font-semibold">Login {reason}</p>
      <p className="text-sm text-muted">Sign in with your mobile number. Your bag stays as it is.</p>
      <button type="button" onClick={() => setOpen(true)} className="rounded-md bg-foreground px-4 py-2 font-semibold text-background">
        Login
      </button>
      <LazyLoginSheet open={open} onClose={() => setOpen(false)} onSignedIn={setCustomer} title={`Login ${reason}`} />
    </div>
  );
}
