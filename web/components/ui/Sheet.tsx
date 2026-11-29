"use client";

import { useEffect, useId, useRef } from "react";
import { createPortal } from "react-dom";

const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

type SheetProps = {
  open: boolean;
  onClose: () => void;
  title: string;
  /** "bottom" slides up on phones and becomes a right-hand panel from 768 px; "left" and "right" are drawers. */
  side?: "bottom" | "left" | "right";
  children: React.ReactNode;
  /** Sticky actions under the scrolling body, e.g. Clear and Apply. */
  footer?: React.ReactNode;
  /** Hide the visible title (it is still the dialog's accessible name). */
  hideTitle?: boolean;
};

const panels = {
  bottom:
    "inset-x-0 bottom-0 max-h-[88vh] rounded-t-sheet animate-sheet-up md:inset-y-0 md:left-auto md:right-0 md:max-h-none md:w-[420px] md:rounded-none md:animate-sheet-right",
  left: "inset-y-0 left-0 w-[88vw] max-w-sm animate-sheet-left",
  right: "inset-y-0 right-0 w-[88vw] max-w-md animate-sheet-right",
};

/**
 * A modal sheet or drawer. While open it traps focus (Tab and Shift+Tab cycle inside), closes on Escape or a tap on the
 * backdrop, stops the page behind from scrolling, and gives focus back to whatever opened it.
 */
export function Sheet({ open, onClose, title, side = "bottom", children, footer, hideTitle = false }: SheetProps) {
  const titleId = useId();
  const panelRef = useRef<HTMLDivElement>(null);
  const closeRef = useRef(onClose);

  useEffect(() => {
    closeRef.current = onClose;
  });

  useEffect(() => {
    if (!open) {
      return;
    }

    const panel = panelRef.current;
    if (!panel) {
      return;
    }

    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const focusables = () => Array.from(panel.querySelectorAll<HTMLElement>(FOCUSABLE)).filter((el) => !el.closest("[inert]"));
    (panel.querySelector<HTMLElement>("[data-autofocus]") ?? focusables()[0] ?? panel).focus();

    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        event.preventDefault();
        closeRef.current();
        return;
      }

      if (event.key !== "Tab") {
        return;
      }

      const items = focusables();
      if (items.length === 0) {
        event.preventDefault();
        panel.focus();
        return;
      }

      const first = items[0];
      const last = items[items.length - 1];
      if (event.shiftKey && (document.activeElement === first || document.activeElement === panel)) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };

    document.addEventListener("keydown", onKey);
    const overflow = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      document.removeEventListener("keydown", onKey);
      document.body.style.overflow = overflow;
      opener?.focus();
    };
  }, [open]);

  if (!open) {
    return null;
  }

  return createPortal(
    <div className="fixed inset-0 z-50">
      <div className="absolute inset-0 animate-fade-in bg-black/50" onClick={() => closeRef.current()} aria-hidden="true" />
      <div ref={panelRef} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} className={`absolute flex flex-col bg-paper shadow-xl outline-none ${panels[side]}`}>
        <div className={`flex items-center justify-between border-b border-grey-200 px-4 py-3 ${hideTitle ? "sr-only" : ""}`}>
          <h2 id={titleId} className="font-display text-lg font-semibold tracking-wide uppercase">
            {title}
          </h2>
          <button type="button" onClick={() => closeRef.current()} className="-mr-2 flex h-11 w-11 items-center justify-center" aria-label="Close">
            <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true">
              <path d="M4 4l12 12M16 4L4 16" stroke="currentColor" strokeWidth="1.8" />
            </svg>
          </button>
        </div>
        <div className="flex-1 overflow-y-auto overscroll-contain px-4 py-4">{children}</div>
        {footer && <div className="border-t border-grey-200 px-4 py-3">{footer}</div>}
      </div>
    </div>,
    document.body,
  );
}
