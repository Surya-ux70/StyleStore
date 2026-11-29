"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import type { OfferItem } from "@/lib/store/types";
import { BackIcon, ChevronIcon } from "./icons";

export const ROTATE_MS = 5000;

/**
 * The rotating offer strip above the top bar (from the admin's Menu and offers). One message at a time; it moves on every
 * few seconds unless the shopper prefers reduced motion, hovers or focuses it, or uses the arrows (which stop it).
 */
export function OfferStrip({ offers }: { offers: OfferItem[] }) {
  const [index, setIndex] = useState(0);
  const [paused, setPaused] = useState(false);
  const [stopped, setStopped] = useState(false);

  useEffect(() => {
    if (offers.length < 2 || paused || stopped || window.matchMedia?.("(prefers-reduced-motion: reduce)").matches) {
      return;
    }

    const timer = setInterval(() => setIndex((i) => (i + 1) % offers.length), ROTATE_MS);
    return () => clearInterval(timer);
  }, [offers.length, paused, stopped]);

  if (offers.length === 0) {
    return null;
  }

  const offer = offers[index % offers.length];
  const step = (by: number) => {
    setStopped(true);
    setIndex((i) => (i + by + offers.length) % offers.length);
  };

  return (
    <div
      className="flex h-8 items-center justify-center bg-ink px-2 text-xs font-medium tracking-wide text-paper"
      onMouseEnter={() => setPaused(true)}
      onMouseLeave={() => setPaused(false)}
      onFocus={() => setPaused(true)}
      onBlur={() => setPaused(false)}
      aria-roledescription="carousel"
      aria-label="Offers"
    >
      {offers.length > 1 && (
        <button type="button" onClick={() => step(-1)} className="flex h-8 w-8 items-center justify-center" aria-label="Previous offer">
          <BackIcon className="h-4 w-4" />
        </button>
      )}
      <p key={index} className="flex-1 animate-fade-in truncate text-center" aria-live={stopped ? "polite" : "off"}>
        {offer.href ? (
          <Link href={offer.href} className="underline-offset-2 hover:underline">
            {offer.text}
          </Link>
        ) : (
          offer.text
        )}
      </p>
      {offers.length > 1 && (
        <button type="button" onClick={() => step(1)} className="flex h-8 w-8 items-center justify-center" aria-label="Next offer">
          <ChevronIcon className="h-4 w-4" />
        </button>
      )}
    </div>
  );
}
