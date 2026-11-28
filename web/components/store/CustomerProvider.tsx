"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import { api } from "@/lib/api";

export type Customer = {
  id: string;
  phone: string;
  name: string | null;
  email: string | null;
  savedSizes: Record<string, string>;
};

type CustomerState = {
  /** undefined while loading, null when signed out. */
  customer: Customer | null | undefined;
  setCustomer: (customer: Customer | null) => void;
  refresh: () => Promise<void>;
  signOut: () => Promise<void>;
};

const CustomerContext = createContext<CustomerState | null>(null);

/** Who is signed in, shared by the account menu, the login sheet and "Login to continue". Read from GET /api/v1/me. */
export function CustomerProvider({ children }: { children: React.ReactNode }) {
  const [customer, setCustomer] = useState<Customer | null | undefined>(undefined);

  const refresh = useCallback(async () => {
    try {
      setCustomer(await api<Customer>("/api/v1/me"));
    } catch {
      // 401 means signed out; any other failure is treated the same way, so the store stays usable.
      setCustomer(null);
    }
  }, []);

  const signOut = useCallback(async () => {
    await api("/api/v1/auth/logout", { method: "POST" });
    setCustomer(null);
  }, []);

  useEffect(() => {
    let active = true;
    api<Customer>("/api/v1/me")
      .then((me) => active && setCustomer(me))
      .catch(() => active && setCustomer(null));
    return () => {
      active = false;
    };
  }, []);

  const value = useMemo(() => ({ customer, setCustomer, refresh, signOut }), [customer, refresh, signOut]);
  return <CustomerContext.Provider value={value}>{children}</CustomerContext.Provider>;
}

export function useCustomer(): CustomerState {
  const state = useContext(CustomerContext);
  if (!state) {
    throw new Error("useCustomer must be used inside <CustomerProvider>.");
  }

  return state;
}
