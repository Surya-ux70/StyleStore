"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useId, useState, type FormEvent } from "react";
import { fetchSuggestions } from "@/lib/store/client";
import { addRecent, clearRecent, readRecent, removeRecent } from "@/lib/store/recent";
import type { MenuItem, Suggestions } from "@/lib/store/types";
import { Picture } from "../ui/Picture";
import { Price } from "../ui/Price";
import { Sheet } from "../ui/Sheet";
import { SearchIcon } from "./icons";
import { useShell } from "./ShellProvider";

export const SUGGEST_DELAY_MS = 200;

/** The search overlay (build plan M4): recent searches and popular categories, then suggestions as the shopper types. */
export function SearchOverlay({ menu }: { menu: MenuItem[] }) {
  const { searchOpen, setSearchOpen } = useShell();
  return searchOpen ? <OpenSearch menu={menu} onClose={() => setSearchOpen(false)} /> : null;
}

function OpenSearch({ menu, onClose }: { menu: MenuItem[]; onClose: () => void }) {
  const router = useRouter();
  const inputId = useId();
  const [text, setText] = useState("");
  const [recent, setRecent] = useState<string[]>(() => readRecent());
  const [results, setResults] = useState<{ q: string; data: Suggestions } | null>(null);
  const q = text.trim();

  useEffect(() => {
    if (q.length < 2) {
      return;
    }

    const controller = new AbortController();
    const timer = setTimeout(() => {
      fetchSuggestions(q, controller.signal)
        .then((data) => setResults({ q, data }))
        .catch(() => undefined);
    }, SUGGEST_DELAY_MS);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [q]);

  const go = (query: string) => {
    const value = query.trim();
    if (!value) return;
    setRecent(addRecent(value));
    onClose();
    router.push(`/search?q=${encodeURIComponent(value)}`);
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    go(text);
  };

  const shown = q.length >= 2 && results?.q === q ? results.data : null;
  const popular = menu.filter((m) => m.type === "category").slice(0, 8);

  return (
    <Sheet open onClose={onClose} title="Search" side="right" hideTitle>
      <form onSubmit={submit} role="search" className="-mx-4 -mt-4 flex items-center gap-2 border-b border-grey-200 px-4 py-2">
        <SearchIcon className="h-5 w-5 shrink-0 text-grey-500" />
        <label htmlFor={inputId} className="sr-only">
          Search products
        </label>
        <input
          id={inputId}
          data-autofocus
          type="search"
          enterKeyHint="search"
          autoComplete="off"
          placeholder="Search shirts, jeans, colours…"
          value={text}
          onChange={(e) => setText(e.target.value)}
          className="h-12 min-w-0 flex-1 bg-transparent text-base outline-none"
        />
      </form>

      {!shown && q.length < 2 && (
        <div className="flex flex-col gap-6 pt-5">
          {recent.length > 0 && (
            <section>
              <div className="mb-2 flex items-center justify-between">
                <h2 className="text-xs font-semibold tracking-widest text-grey-500 uppercase">Recent searches</h2>
                <button type="button" className="text-xs underline" onClick={() => setRecent(clearRecent())}>
                  Clear
                </button>
              </div>
              <ul className="flex flex-col">
                {recent.map((r) => (
                  <li key={r} className="flex items-center justify-between">
                    <button type="button" onClick={() => go(r)} className="flex-1 py-2 text-left text-sm">
                      {r}
                    </button>
                    <button type="button" onClick={() => setRecent(removeRecent(r))} className="flex h-9 w-9 items-center justify-center text-grey-500" aria-label={`Remove ${r}`}>
                      ×
                    </button>
                  </li>
                ))}
              </ul>
            </section>
          )}
          {popular.length > 0 && (
            <section>
              <h2 className="mb-2 text-xs font-semibold tracking-widest text-grey-500 uppercase">Popular categories</h2>
              <ul className="flex flex-wrap gap-2">
                {popular.map((c) => (
                  <li key={c.href}>
                    <Link href={c.href} onClick={onClose} className="inline-flex h-9 items-center border border-grey-200 px-3 text-sm hover:border-ink">
                      {c.name}
                    </Link>
                  </li>
                ))}
              </ul>
            </section>
          )}
        </div>
      )}

      {shown && (
        <div className="flex flex-col gap-5 pt-4" aria-live="polite">
          {shown.categories.length > 0 && (
            <ul className="flex flex-wrap gap-2">
              {shown.categories.map((c) => (
                <li key={c.slug}>
                  <Link href={`/collections/${c.slug}`} onClick={onClose} className="inline-flex h-9 items-center border border-grey-200 px-3 text-sm hover:border-ink">
                    {c.name}
                  </Link>
                </li>
              ))}
            </ul>
          )}
          {shown.products.length > 0 ? (
            <ul className="flex flex-col gap-3">
              {shown.products.map((p) => (
                <li key={p.id}>
                  <Link href={`/products/${p.slug}`} onClick={() => (addRecent(q), onClose())} className="flex items-center gap-3">
                    <Picture keys={p.image?.variants} variants={["thumb", "card"]} sizes="56px" alt="" className="w-14 shrink-0" />
                    <span className="flex flex-col">
                      <span className="text-sm">{p.title}</span>
                      <Price priceMinor={p.priceMinor} size="sm" />
                    </span>
                  </Link>
                </li>
              ))}
            </ul>
          ) : (
            <p className="text-sm text-grey-500">No products start with “{q}”. Press Enter to search everything.</p>
          )}
          <button type="button" onClick={() => go(q)} className="self-start text-sm font-semibold underline underline-offset-4">
            See all results for “{q}”
          </button>
        </div>
      )}
    </Sheet>
  );
}
