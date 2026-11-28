"use client";

import { useEffect, useId, useRef, type ReactNode } from "react";

/** A dialog over the page: Escape or the close button closes it, focus moves in and returns afterwards. */
export function Modal({ title, onClose, children, wide }: { title: string; onClose: () => void; children: ReactNode; wide?: boolean }) {
  const id = useId();
  const panel = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    const first = panel.current?.querySelector<HTMLElement>("input, select, textarea, button:not([data-close])");
    (first ?? panel.current)?.focus();
    return () => previous?.focus?.();
  }, []);

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 p-4 sm:items-center" onKeyDown={(e) => e.key === "Escape" && onClose()}>
      <div ref={panel} tabIndex={-1} role="dialog" aria-modal="true" aria-labelledby={id} className={`w-full ${wide ? "max-w-4xl" : "max-w-md"} rounded-lg bg-background p-6 shadow-xl`}>
        <div className="mb-4 flex items-center justify-between gap-4">
          <h2 id={id} className="text-lg font-bold">
            {title}
          </h2>
          <button type="button" data-close aria-label="Close" className="text-xl text-muted" onClick={onClose}>
            ×
          </button>
        </div>
        {children}
      </div>
    </div>
  );
}
