"use client";

import dynamic from "next/dynamic";
import { useState } from "react";
import type { DetailMedia } from "@/lib/store/types";
import { Picture } from "../ui/Picture";

// The viewer (and its zoom-size photos) loads only when a shopper opens it.
const ZoomViewer = dynamic(() => import("./ZoomViewer").then((m) => m.ZoomViewer), { ssr: false });

const VARIANTS = ["card", "card2x", "detail"];

/**
 * The product photos of the chosen colour (LLD page anatomy): a full-width swipeable gallery with dots on phones, a
 * two-column grid from 1024 px. Tapping a photo opens the zoom viewer.
 */
export function Gallery({ media, title }: { media: DetailMedia[]; title: string }) {
  const [active, setActive] = useState(0);
  const [zoomAt, setZoomAt] = useState<number | null>(null);

  if (media.length === 0) {
    return <div className="aspect-[4/5] w-full bg-grey-50" role="img" aria-label={`${title}: photos coming soon`} />;
  }

  return (
    <div className="relative">
      <ul
        className="no-scrollbar flex snap-x snap-mandatory overflow-x-auto lg:grid lg:snap-none lg:grid-cols-2 lg:gap-2 lg:overflow-visible"
        onScroll={(e) => setActive(Math.round(e.currentTarget.scrollLeft / Math.max(e.currentTarget.clientWidth, 1)))}
        aria-label={`${title} photos`}
      >
        {media.map((photo, i) => (
          <li key={photo.id} className="w-full shrink-0 snap-start">
            <button type="button" onClick={() => setZoomAt(i)} className="block w-full cursor-zoom-in" aria-label={`Zoom photo ${i + 1} of ${media.length}`}>
              <Picture keys={photo.variants} variants={VARIANTS} sizes="(min-width: 1024px) 30vw, 100vw" alt={photo.alt || title} priority={i === 0} />
            </button>
          </li>
        ))}
      </ul>
      {media.length > 1 && (
        <div className="pointer-events-none absolute inset-x-0 bottom-3 flex justify-center gap-1.5 lg:hidden" aria-hidden="true">
          {media.map((photo, i) => (
            <span key={photo.id} className={`h-1.5 rounded-full transition-all ${i === active ? "w-4 bg-ink" : "w-1.5 bg-ink/30"}`} />
          ))}
        </div>
      )}
      {zoomAt !== null && <ZoomViewer media={media} startIndex={zoomAt} onClose={() => setZoomAt(null)} />}
    </div>
  );
}

/** The photos to show for a colour: its own photos first (in the admin's order), then photos shared by all colours. */
export function photosFor(media: DetailMedia[], colourId: string | null): DetailMedia[] {
  const own = media.filter((m) => m.colourId === colourId);
  const shared = media.filter((m) => m.colourId === null);
  return own.length + shared.length > 0 ? [...own, ...shared] : media.slice(0, 8);
}
