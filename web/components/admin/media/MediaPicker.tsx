"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import { firstProblem } from "@/lib/admin/errors";
import type { MediaState } from "@/lib/admin/types";
import { variantUrl, type VariantKeys } from "@/lib/media";
import { Modal } from "../ui/Modal";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import type { Purpose } from "./MediaLibrary";

/** The stored key of the first size that exists, WebP (pages keep one key; the store derives the other sizes from it). */
export function pickKey(keys: VariantKeys, sizes: string[]): string | null {
  for (const size of [...sizes, ...Object.keys(keys)]) {
    const key = keys[size]?.webp ?? keys[size]?.avif;
    if (key) return key;
  }

  return null;
}

/**
 * Chooses a processed photo from the media library. <paramref name="sizes"/> says which size's key to hand back first (for
 * example "large" for desktop banners). Upload new photos in Media.
 */
export function MediaPicker({ title, purposes, crop, sizes, onPick, onClose }: { title: string; purposes: Purpose[]; crop?: "desktop" | "mobile"; sizes: string[]; onPick: (key: string, media: MediaState) => void; onClose: () => void }) {
  const [purpose, setPurpose] = useState(purposes[0]);
  const [items, setItems] = useState<{ purpose: Purpose; list: MediaState[] } | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    api<{ items: MediaState[] }>(`/api/v1/admin/media?purpose=${purpose}&limit=200`)
      .then(({ items: list }) => active && setItems({ purpose, list: list.filter((m) => m.status === "ready" && (!crop || purpose !== "banner" || m.crop === crop)) }))
      .catch((e: unknown) => active && setError(firstProblem(e, "The library could not be loaded.")));
    return () => {
      active = false;
    };
  }, [purpose, crop]);

  const list = items?.purpose === purpose ? items.list : null;

  return (
    <Modal title={title} onClose={onClose} wide>
      {purposes.length > 1 && (
        <div role="tablist" aria-label="Library" className="mb-3 flex gap-1 border-b border-line">
          {purposes.map((p) => (
            <button key={p} type="button" role="tab" aria-selected={p === purpose} onClick={() => setPurpose(p)} className={`-mb-px border-b-2 px-3 py-1.5 text-sm font-semibold capitalize ${p === purpose ? "border-foreground" : "border-transparent text-muted"}`}>
              {p}
            </button>
          ))}
        </div>
      )}
      {error && <ErrorState message={error} />}
      {!list && !error && <Loading />}
      {list && list.length === 0 && <EmptyState title="No processed photos here">Upload them in Media{crop ? ` (${crop} banners)` : ""}.</EmptyState>}
      {list && list.length > 0 && (
        <ul className="grid max-h-[60vh] grid-cols-3 gap-3 overflow-y-auto sm:grid-cols-4">
          {list.map((m) => {
            const key = pickKey(m.variantKeys, sizes);
            const src = variantUrl(m.variantKeys, "thumb");
            return (
              <li key={m.id}>
                <button type="button" disabled={!key} onClick={() => key && onPick(key, m)} className="flex w-full flex-col gap-1 rounded border border-line p-1 text-left text-xs hover:border-foreground" aria-label={`Use ${m.alt || m.fileName || "photo"}`}>
                  {/* Library thumbnails are pre-sized by the worker. */}
                  {/* eslint-disable-next-line @next/next/no-img-element */}
                  {src && <img src={src} alt="" className="aspect-[4/5] w-full rounded object-cover" />}
                  <span className="truncate">{m.alt || m.fileName}</span>
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </Modal>
  );
}
