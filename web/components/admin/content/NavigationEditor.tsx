"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { flattenCategories } from "@/lib/admin/types";
import { Button, Select, TextInput } from "../ui/Form";
import { ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";
import type { Choices } from "./BlockFields";

export type MenuEntry = { type: "category" | "collection" | "link"; id?: string | null; label?: string | null; href?: string | null };
export type Offer = { text: string; href?: string | null };
type Navigation = { menu: MenuEntry[] | null; offers: Offer[]; publishedAt: string | null };

/** The menu drawer and the offer strip (GET/PUT /admin/navigation). Saving makes them live straight away. */
export function NavigationEditor({ choices }: { choices: Choices }) {
  const toast = useToast();
  const [custom, setCustom] = useState(false);
  const [menu, setMenu] = useState<MenuEntry[]>([]);
  const [offers, setOffers] = useState<Offer[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  useEffect(() => {
    api<Navigation>("/api/v1/admin/navigation").then(
      (n) => {
        setCustom(n.menu !== null);
        setMenu(n.menu ?? []);
        setOffers(n.offers);
        setLoaded(true);
      },
      (e: unknown) => setError(firstProblem(e, "The navigation could not be loaded.")),
    );
  }, []);

  if (error) return <ErrorState message={error} />;
  if (!loaded) return <Loading />;

  const setEntry = (i: number, change: Partial<MenuEntry>) => setMenu(menu.map((m, j) => (j === i ? { ...m, ...change } : m)));
  const moveEntry = (i: number, by: -1 | 1) => {
    const j = i + by;
    if (j < 0 || j >= menu.length) return;
    const next = [...menu];
    [next[i], next[j]] = [next[j], next[i]];
    setMenu(next);
  };

  const save = async () => {
    setErrors({});
    try {
      const body = {
        menu: custom ? menu.map((m) => (m.type === "link" ? { type: "link", label: m.label ?? "", href: m.href ?? "" } : { type: m.type, id: m.id || null })) : null,
        offers: offers.map((o) => ({ text: o.text, href: o.href || null })),
      };
      await api("/api/v1/admin/navigation", { method: "PUT", body });
      toast.info("Navigation saved; the store shows it within a minute.");
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The navigation could not be saved."));
    }
  };

  const err = (key: string) => errors[key]?.[0];

  return (
    <div className="flex max-w-3xl flex-col gap-6">
      <section className="flex flex-col gap-3">
        <h2 className="text-lg font-bold">Menu</h2>
        <fieldset className="flex gap-6 text-sm">
          <legend className="sr-only">Menu content</legend>
          <label className="flex items-center gap-2">
            <input type="radio" name="menu-mode" checked={!custom} onChange={() => setCustom(false)} /> Automatic: categories, then collections
          </label>
          <label className="flex items-center gap-2">
            <input type="radio" name="menu-mode" checked={custom} onChange={() => setCustom(true)} /> My own list
          </label>
        </fieldset>
        {custom && (
          <>
            {err("menu") && <p className="text-sm text-sale">{err("menu")}</p>}
            <ol aria-label="Menu entries" className="flex flex-col gap-2">
              {menu.map((entry, i) => (
                <li key={i} className="flex flex-wrap items-end gap-2 rounded-md border border-line p-2">
                  <div className="w-36">
                    <Select label="Entry" value={entry.type} onChange={(e) => setEntry(i, { type: e.target.value as MenuEntry["type"], id: null })} error={err(`menu[${i}].type`)} options={[{ value: "category", label: "Category" }, { value: "collection", label: "Collection" }, { value: "link", label: "Link" }]} />
                  </div>
                  {entry.type === "category" && (
                    <div className="min-w-48 flex-1">
                      <Select label="Category" value={entry.id ?? ""} onChange={(e) => setEntry(i, { id: e.target.value })} error={err(`menu[${i}].id`)} placeholder="Choose…" options={flattenCategories(choices.categories).filter((c) => c.depth === 0).map(({ category }) => ({ value: category.id, label: category.name }))} />
                    </div>
                  )}
                  {entry.type === "collection" && (
                    <div className="min-w-48 flex-1">
                      <Select label="Collection" value={entry.id ?? ""} onChange={(e) => setEntry(i, { id: e.target.value })} error={err(`menu[${i}].id`)} placeholder="Choose…" options={choices.collections.map((c) => ({ value: c.id, label: c.title }))} />
                    </div>
                  )}
                  {entry.type === "link" && (
                    <>
                      <div className="w-40">
                        <TextInput label="Label" value={entry.label ?? ""} onChange={(e) => setEntry(i, { label: e.target.value })} error={err(`menu[${i}].label`)} />
                      </div>
                      <div className="min-w-40 flex-1">
                        <TextInput label="Link" value={entry.href ?? ""} onChange={(e) => setEntry(i, { href: e.target.value })} error={err(`menu[${i}].href`)} placeholder="/track" />
                      </div>
                    </>
                  )}
                  <button type="button" aria-label={`Move entry ${i + 1} up`} className="px-1" onClick={() => moveEntry(i, -1)}>
                    ↑
                  </button>
                  <button type="button" aria-label={`Move entry ${i + 1} down`} className="px-1" onClick={() => moveEntry(i, 1)}>
                    ↓
                  </button>
                  <button type="button" className="text-sm text-sale underline" onClick={() => setMenu(menu.filter((_, j) => j !== i))}>
                    Remove
                  </button>
                </li>
              ))}
            </ol>
            <div>
              <Button onClick={() => setMenu([...menu, { type: "category", id: null }])} disabled={menu.length >= 20}>
                Add entry
              </Button>
            </div>
            <p className="text-xs text-muted">Categories and collections without live products are left out of the store&apos;s menu.</p>
          </>
        )}
      </section>

      <section className="flex flex-col gap-3">
        <h2 className="text-lg font-bold">Offer strip</h2>
        <p className="text-sm text-muted">Short messages that rotate above the header, up to five.</p>
        {err("offers") && <p className="text-sm text-sale">{err("offers")}</p>}
        {offers.map((offer, i) => (
          <div key={i} className="flex flex-wrap items-end gap-2">
            <div className="min-w-60 flex-1">
              <TextInput label={`Offer ${i + 1}`} value={offer.text} onChange={(e) => setOffers(offers.map((o, j) => (j === i ? { ...o, text: e.target.value } : o)))} error={err(`offers[${i}].text`)} maxLength={100} />
            </div>
            <div className="w-48">
              <TextInput label="Link (optional)" value={offer.href ?? ""} onChange={(e) => setOffers(offers.map((o, j) => (j === i ? { ...o, href: e.target.value } : o)))} error={err(`offers[${i}].href`)} />
            </div>
            <button type="button" className="pb-2 text-sm text-sale underline" onClick={() => setOffers(offers.filter((_, j) => j !== i))}>
              Remove
            </button>
          </div>
        ))}
        <div>
          <Button onClick={() => setOffers([...offers, { text: "", href: "" }])} disabled={offers.length >= 5}>
            Add offer
          </Button>
        </div>
      </section>

      <div className="flex justify-end">
        <Button variant="primary" onClick={save}>
          Save navigation
        </Button>
      </div>
    </div>
  );
}
