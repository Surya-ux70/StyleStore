"use client";

import { useSyncExternalStore } from "react";

const EVENT = "store:locationchange";

function subscribe(onChange: () => void) {
  window.addEventListener("popstate", onChange);
  window.addEventListener(EVENT, onChange);
  return () => {
    window.removeEventListener("popstate", onChange);
    window.removeEventListener(EVENT, onChange);
  };
}

/**
 * The page's query string, read without useSearchParams so prerendered pages keep their static content: the server and the
 * first client render see "" (the unfiltered page), then the real query takes over right after hydration.
 */
export function useLocationSearch(): string {
  return useSyncExternalStore(
    subscribe,
    () => window.location.search,
    () => "",
  );
}

/** Replaces the URL (no new history entry, no server round trip) and tells useLocationSearch about it. */
export function replaceUrl(url: string) {
  window.history.replaceState(window.history.state, "", url);
  window.dispatchEvent(new Event(EVENT));
}
