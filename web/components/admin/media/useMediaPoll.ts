"use client";

import { useEffect } from "react";
import { api } from "@/lib/api";
import type { MediaState } from "@/lib/admin/types";

export const MEDIA_POLL_MS = 2000;

/**
 * While any of <paramref name="items"/> is processing, asks the API for their state every 2 seconds and hands back the
 * changed ones, so the page can swap them in.
 */
export function useMediaPoll(items: { id: string; status: string }[], onChanged: (changed: MediaState[]) => void) {
  const pending = items
    .filter((m) => m.status === "processing")
    .map((m) => m.id)
    .join(",");

  useEffect(() => {
    if (!pending) {
      return;
    }

    const timer = setInterval(async () => {
      try {
        const { items: latest } = await api<{ items: MediaState[] }>(`/api/v1/admin/media?ids=${pending}`);
        const changed = latest.filter((m) => m.status !== "processing");
        if (changed.length > 0) {
          onChanged(changed);
        }
      } catch {
        // Try again on the next tick.
      }
    }, MEDIA_POLL_MS);
    return () => clearInterval(timer);
  }, [pending, onChanged]);
}
