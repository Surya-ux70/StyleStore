"use client";

import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { fallbackSrc, srcSet } from "@/lib/images";
import type { DetailMedia } from "@/lib/store/types";
import { BackIcon, ChevronIcon } from "../store/icons";

const MAX_SCALE = 4;

type View = { scale: number; x: number; y: number };
const RESET: View = { scale: 1, x: 0, y: 0 };

/**
 * Full-screen photo viewer (LLD: "full-screen zoom on tap"). It loads the 2,000 px zoom size only when opened. Pinch or
 * double-tap to zoom, drag to pan, arrows or keys to move between photos, Escape to close.
 */
export function ZoomViewer({ media, startIndex, onClose }: { media: DetailMedia[]; startIndex: number; onClose: () => void }) {
  const [index, setIndex] = useState(startIndex);
  const [view, setView] = useState<View>(RESET);
  const pointers = useRef(new Map<number, { x: number; y: number }>());
  const gesture = useRef<{ distance: number; scale: number; x: number; y: number; px: number; py: number } | null>(null);
  const lastTap = useRef(0);
  const closeRef = useRef<HTMLButtonElement>(null);
  const closeFn = useRef(onClose);

  useEffect(() => {
    closeFn.current = onClose;
  });

  useEffect(() => {
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    closeRef.current?.focus();
    const overflow = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      document.body.style.overflow = overflow;
      opener?.focus();
    };
  }, []);

  const go = (by: number) => {
    setIndex((i) => (i + by + media.length) % media.length);
    setView(RESET);
  };

  const onKeyDown = (event: React.KeyboardEvent) => {
    if (event.key === "Escape") closeFn.current();
    else if (event.key === "ArrowRight") go(1);
    else if (event.key === "ArrowLeft") go(-1);
    else if (event.key === "Tab") {
      // Keep focus inside: the viewer has only its three buttons.
      const buttons = Array.from((event.currentTarget as HTMLElement).querySelectorAll<HTMLButtonElement>("button"));
      const at = buttons.indexOf(document.activeElement as HTMLButtonElement);
      event.preventDefault();
      buttons[(at + (event.shiftKey ? -1 : 1) + buttons.length) % buttons.length]?.focus();
    }
  };

  const onPointerDown = (event: React.PointerEvent) => {
    (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
    pointers.current.set(event.pointerId, { x: event.clientX, y: event.clientY });
    const points = [...pointers.current.values()];
    gesture.current = {
      distance: points.length === 2 ? Math.hypot(points[0].x - points[1].x, points[0].y - points[1].y) : 0,
      scale: view.scale,
      x: view.x,
      y: view.y,
      px: event.clientX,
      py: event.clientY,
    };

    if (points.length === 1) {
      const now = Date.now();
      if (now - lastTap.current < 300) {
        setView((v) => (v.scale > 1 ? RESET : { scale: 2.5, x: 0, y: 0 }));
      }

      lastTap.current = now;
    }
  };

  const onPointerMove = (event: React.PointerEvent) => {
    if (!pointers.current.has(event.pointerId) || !gesture.current) return;
    pointers.current.set(event.pointerId, { x: event.clientX, y: event.clientY });
    const points = [...pointers.current.values()];
    const start = gesture.current;
    if (points.length === 2 && start.distance > 0) {
      const distance = Math.hypot(points[0].x - points[1].x, points[0].y - points[1].y);
      const scale = Math.min(MAX_SCALE, Math.max(1, (start.scale * distance) / start.distance));
      setView((v) => ({ ...v, scale }));
    } else if (points.length === 1 && view.scale > 1) {
      setView((v) => ({ ...v, x: start.x + (event.clientX - start.px), y: start.y + (event.clientY - start.py) }));
    }
  };

  const onPointerUp = (event: React.PointerEvent) => {
    pointers.current.delete(event.pointerId);
    gesture.current = null;
    if (view.scale <= 1.02) setView(RESET);
  };

  const photo = media[index];
  const sizes = ["detail", "zoom"];
  return createPortal(
    <div role="dialog" aria-modal="true" aria-label="Photo viewer" className="fixed inset-0 z-[70] flex flex-col bg-paper" onKeyDown={onKeyDown}>
      <div className="flex items-center justify-between px-2 py-2">
        <p className="px-2 text-sm text-grey-500" aria-live="polite">
          {index + 1} / {media.length}
        </p>
        <button ref={closeRef} type="button" onClick={() => closeFn.current()} className="flex h-11 w-11 items-center justify-center" aria-label="Close photo viewer">
          <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true">
            <path d="M4 4l12 12M16 4L4 16" stroke="currentColor" strokeWidth="1.8" />
          </svg>
        </button>
      </div>
      <div className="relative flex-1 touch-none overflow-hidden select-none" onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerUp} onPointerCancel={onPointerUp}>
        <picture key={photo.id}>
          <source type="image/avif" srcSet={srcSet(photo.variants, "avif", sizes)} sizes="100vw" />
          <source type="image/webp" srcSet={srcSet(photo.variants, "webp", sizes)} sizes="100vw" />
          <img
            src={fallbackSrc(photo.variants, ["zoom", "detail"]) ?? ""}
            alt={photo.alt}
            draggable={false}
            className="absolute inset-0 m-auto h-full w-full object-contain transition-transform duration-75"
            style={{ transform: `translate(${view.x}px, ${view.y}px) scale(${view.scale})` }}
          />
        </picture>
      </div>
      {media.length > 1 && (
        <div className="flex justify-center gap-6 py-3">
          <button type="button" onClick={() => go(-1)} className="flex h-11 w-11 items-center justify-center border border-grey-200" aria-label="Previous photo">
            <BackIcon />
          </button>
          <button type="button" onClick={() => go(1)} className="flex h-11 w-11 items-center justify-center border border-grey-200" aria-label="Next photo">
            <ChevronIcon className="h-5 w-5" />
          </button>
        </div>
      )}
    </div>,
    document.body,
  );
}
