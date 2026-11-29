"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useState, type FormEvent } from "react";
import { addRecent } from "@/lib/store/recent";
import type { MenuItem } from "@/lib/store/types";
import { ListingView } from "./ListingView";

/**
 * The search results page body (browser-rendered, not indexed): the query from the URL, a search box, and the listing grid
 * with filters, sorted by relevance by default. No results: popular categories instead.
 */
export function SearchResults({ popular }: { popular: MenuItem[] }) {
  const router = useRouter();
  const q = (useSearchParams().get("q") ?? "").trim();
  const [text, setText] = useState(q);
  const [shownFor, setShownFor] = useState(q);
  if (shownFor !== q) {
    // A new search arrived through the overlay: show it in the box.
    setShownFor(q);
    setText(q);
  }

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const value = text.trim();
    if (value) {
      addRecent(value);
      router.push(`/search?q=${encodeURIComponent(value)}`);
    }
  };

  const categories = (
    <div className="flex flex-col gap-3">
      <p>{q ? `No results for “${q}”. Check the spelling or try a broader word.` : "What are you looking for?"}</p>
      {popular.length > 0 && (
        <>
          <p className="text-sm font-semibold uppercase">Popular categories</p>
          <ul className="flex flex-wrap gap-2">
            {popular.map((c) => (
              <li key={c.href}>
                <Link href={c.href} className="inline-flex h-9 items-center border border-grey-200 px-3 text-sm hover:border-ink">
                  {c.name}
                </Link>
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );

  return (
    <>
      <form onSubmit={submit} role="search" className="flex gap-2 pt-4 pb-2">
        <label htmlFor="search-page-q" className="sr-only">
          Search products
        </label>
        <input id="search-page-q" type="search" enterKeyHint="search" value={text} onChange={(e) => setText(e.target.value)} placeholder="Search" className="h-11 min-w-0 flex-1 border border-grey-200 px-3 focus:border-ink" />
        <button type="submit" className="h-11 bg-ink px-5 text-sm font-semibold text-paper uppercase">
          Search
        </button>
      </form>
      <h1 className="pt-2 pb-4 font-display text-2xl font-bold uppercase">{q ? `Results for “${q}”` : "Search"}</h1>
      {q ? <ListingView key={q} scope={{ q }} pathname="/search" defaultSort="relevance" keep={{ q }} empty={categories} /> : categories}
    </>
  );
}
