"use client";

import { createContext, useCallback, useContext, useMemo, useRef, useState } from "react";

type Toast = { id: number; message: string; tone: "info" | "error" };

type ToastApi = {
  /** A short confirmation ("Saved"). Disappears after a few seconds. */
  info: (message: string) => void;
  /** Something went wrong. Stays a little longer. */
  error: (message: string) => void;
};

const ToastContext = createContext<ToastApi | null>(null);

export const TOAST_MS = { info: 4000, error: 8000 };

/** Toasts for the admin: polite announcements in a live region, newest at the bottom, dismissable. */
export function ToastProvider({ children }: { children: React.ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([]);
  const next = useRef(1);

  const dismiss = useCallback((id: number) => setToasts((all) => all.filter((t) => t.id !== id)), []);
  const push = useCallback(
    (message: string, tone: Toast["tone"]) => {
      const id = next.current++;
      setToasts((all) => [...all.slice(-3), { id, message, tone }]);
      setTimeout(() => dismiss(id), TOAST_MS[tone]);
    },
    [dismiss],
  );
  const value = useMemo<ToastApi>(() => ({ info: (m) => push(m, "info"), error: (m) => push(m, "error") }), [push]);

  return (
    <ToastContext.Provider value={value}>
      {children}
      <div aria-live="polite" className="pointer-events-none fixed bottom-4 right-4 z-50 flex w-80 max-w-[calc(100vw-2rem)] flex-col gap-2">
        {toasts.map((toast) => (
          <div
            key={toast.id}
            role={toast.tone === "error" ? "alert" : "status"}
            className={`pointer-events-auto flex items-start justify-between gap-3 rounded-md border bg-background px-4 py-3 text-sm shadow-lg ${
              toast.tone === "error" ? "border-sale text-sale" : "border-line"
            }`}
          >
            <span>{toast.message}</span>
            <button type="button" aria-label="Dismiss" className="text-muted" onClick={() => dismiss(toast.id)}>
              ×
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}

export function useToast(): ToastApi {
  const toast = useContext(ToastContext);
  if (!toast) {
    throw new Error("useToast needs a ToastProvider (the admin shell has one).");
  }

  return toast;
}
