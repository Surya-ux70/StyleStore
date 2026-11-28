"use client";

import { createContext, useCallback, useContext, useEffect, useRef, useState } from "react";

export type ConfirmOptions = {
  title: string;
  message?: string;
  confirmLabel?: string;
  /** Destructive actions (delete, archive) get a red button. */
  danger?: boolean;
};

type Pending = ConfirmOptions & { resolve: (ok: boolean) => void };

const ConfirmContext = createContext<((options: ConfirmOptions) => Promise<boolean>) | null>(null);

/** One confirm dialog for the admin: `if (await confirm({ title: "Delete photo?" })) …`. Escape or Cancel answers no. */
export function ConfirmProvider({ children }: { children: React.ReactNode }) {
  const [pending, setPending] = useState<Pending | null>(null);
  const confirm = useCallback((options: ConfirmOptions) => new Promise<boolean>((resolve) => setPending({ ...options, resolve })), []);

  const answer = (ok: boolean) => {
    pending?.resolve(ok);
    setPending(null);
  };

  return (
    <ConfirmContext.Provider value={confirm}>
      {children}
      {pending && <Dialog pending={pending} onAnswer={answer} />}
    </ConfirmContext.Provider>
  );
}

function Dialog({ pending, onAnswer }: { pending: Pending; onAnswer: (ok: boolean) => void }) {
  const cancel = useRef<HTMLButtonElement>(null);
  const previous = useRef<Element | null>(null);

  useEffect(() => {
    previous.current = document.activeElement;
    cancel.current?.focus(); // the safe choice has focus
    return () => (previous.current as HTMLElement | null)?.focus?.();
  }, []);

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 p-4"
      onKeyDown={(event) => event.key === "Escape" && onAnswer(false)}
    >
      <div role="alertdialog" aria-modal="true" aria-labelledby="confirm-title" aria-describedby="confirm-message" className="w-full max-w-sm rounded-lg bg-background p-6 shadow-xl">
        <h2 id="confirm-title" className="text-lg font-bold">
          {pending.title}
        </h2>
        {pending.message && (
          <p id="confirm-message" className="mt-2 text-sm text-muted">
            {pending.message}
          </p>
        )}
        <div className="mt-6 flex justify-end gap-2">
          <button ref={cancel} type="button" className="rounded-md border border-line px-4 py-2 text-sm font-semibold" onClick={() => onAnswer(false)}>
            Cancel
          </button>
          <button
            type="button"
            className={`rounded-md px-4 py-2 text-sm font-semibold text-white ${pending.danger ? "bg-sale" : "bg-foreground"}`}
            onClick={() => onAnswer(true)}
          >
            {pending.confirmLabel ?? "Confirm"}
          </button>
        </div>
      </div>
    </div>
  );
}

export function useConfirm(): (options: ConfirmOptions) => Promise<boolean> {
  const confirm = useContext(ConfirmContext);
  if (!confirm) {
    throw new Error("useConfirm needs a ConfirmProvider (the admin shell has one).");
  }

  return confirm;
}
