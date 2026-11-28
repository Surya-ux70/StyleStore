"use client";

import { closestCenter, DndContext, KeyboardSensor, PointerSensor, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { arrayMove, SortableContext, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { flattenCategories, rupees, toPaise, type AdminCategory, type AdminProductPage } from "@/lib/admin/types";
import { StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, TextInput } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

type CollectionRow = { id: string; slug: string; title: string; isManual: boolean; productCount: number };
type Rules = { tags: string[]; categoryIds: string[]; minPriceMinor: number | null; maxPriceMinor: number | null; newWithinDays: number | null };
type CollectionProduct = { id: string; title: string; slug: string; status: string; position: number };
export type AdminCollection = CollectionRow & { rules: Rules | null; products: CollectionProduct[] };

type Draft = { title: string; slug: string; isManual: boolean; products: { id: string; title: string; status: string }[]; tags: string; categoryIds: string[]; minPrice: string; maxPrice: string; newWithinDays: string };

const emptyDraft: Draft = { title: "", slug: "", isManual: true, products: [], tags: "", categoryIds: [], minPrice: "", maxPrice: "", newWithinDays: "" };

function draftOf(c: AdminCollection): Draft {
  return {
    title: c.title,
    slug: c.slug,
    isManual: c.isManual,
    products: c.products.map((p) => ({ id: p.id, title: p.title, status: p.status })),
    tags: c.rules?.tags.join(", ") ?? "",
    categoryIds: c.rules?.categoryIds ?? [],
    minPrice: c.rules?.minPriceMinor ? String(c.rules.minPriceMinor / 100) : "",
    maxPrice: c.rules?.maxPriceMinor ? String(c.rules.maxPriceMinor / 100) : "",
    newWithinDays: c.rules?.newWithinDays ? String(c.rules.newWithinDays) : "",
  };
}

/** The body for POST/PUT /admin/collections: a hand-picked list in order, or rules. */
export function collectionBody(d: Draft) {
  const base = { title: d.title.trim(), slug: d.slug.trim() || null, isManual: d.isManual };
  if (d.isManual) {
    return { ...base, productIds: d.products.map((p) => p.id) };
  }

  return {
    ...base,
    rules: {
      tags: d.tags.split(",").map((t) => t.trim()).filter(Boolean),
      categoryIds: d.categoryIds,
      minPriceMinor: d.minPrice.trim() ? toPaise(d.minPrice) : null,
      maxPriceMinor: d.maxPrice.trim() ? toPaise(d.maxPrice) : null,
      newWithinDays: d.newWithinDays.trim() ? Number(d.newWithinDays) : null,
    },
  };
}

/** Collections (build plan 7.5): hand-picked product lists in order, or rules by tag, category, price and newness. */
export function CollectionsTab() {
  const toast = useToast();
  const confirm = useConfirm();
  const [rows, setRows] = useState<CollectionRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<{ id: string | null; draft: Draft; matched: CollectionProduct[] } | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    api<CollectionRow[]>("/api/v1/admin/collections").then(setRows, (e: unknown) => setError(firstProblem(e, "Collections could not be loaded.")));
  }, [reload]);

  if (error) return <ErrorState message={error} />;
  if (!rows) return <Loading />;

  const edit = async (id: string) => {
    try {
      const c = await api<AdminCollection>(`/api/v1/admin/collections/${id}`);
      setOpen({ id, draft: draftOf(c), matched: c.products });
    } catch (e) {
      toast.error(firstProblem(e, "The collection could not be opened."));
    }
  };

  const remove = async (row: CollectionRow) => {
    if (!(await confirm({ title: `Delete ${row.title}?`, message: "Its products stay; only the collection goes.", confirmLabel: "Delete", danger: true }))) return;
    try {
      await api(`/api/v1/admin/collections/${row.id}`, { method: "DELETE" });
      setReload((n) => n + 1);
      toast.info(`${row.title} deleted.`);
    } catch (e) {
      toast.error(firstProblem(e, "The collection could not be deleted."));
    }
  };

  if (open) {
    return (
      <CollectionEditor
        id={open.id}
        initial={open.draft}
        matched={open.matched}
        onClose={(changed) => {
          setOpen(null);
          if (changed) setReload((n) => n + 1);
        }}
      />
    );
  }

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="primary" onClick={() => setOpen({ id: null, draft: emptyDraft, matched: [] })}>
          New collection
        </Button>
      </div>
      {rows.length === 0 ? (
        <EmptyState title="No collections yet">A collection is a list of products for a menu entry, a homepage rail or a campaign.</EmptyState>
      ) : (
        <ul className="flex flex-col divide-y divide-line rounded-lg border border-line">
          {rows.map((row) => (
            <li key={row.id} className="flex items-center gap-3 px-4 py-3 text-sm">
              <span className="flex-1">
                <span className="font-semibold">{row.title}</span> <span className="font-mono text-xs text-muted">/collections/{row.slug}</span>
              </span>
              <span className="text-muted">{row.isManual ? "Hand-picked" : "Automatic"}</span>
              <span className="w-24 text-right">{row.productCount} products</span>
              <button type="button" className="underline" onClick={() => edit(row.id)}>
                Edit
              </button>
              <button type="button" className="text-sale underline" onClick={() => remove(row)}>
                Delete
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function CollectionEditor({ id, initial, matched, onClose }: { id: string | null; initial: Draft; matched: CollectionProduct[]; onClose: (changed: boolean) => void }) {
  const toast = useToast();
  const [draft, setDraft] = useState(initial);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [categories, setCategories] = useState<AdminCategory[]>([]);
  const [query, setQuery] = useState("");
  const [results, setResults] = useState<{ id: string; title: string; status: string }[]>([]);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }));
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => setDraft((d) => ({ ...d, [key]: value }));

  useEffect(() => {
    api<AdminCategory[]>("/api/v1/admin/categories").then(setCategories, () => setCategories([]));
  }, []);

  const find = async (event: { preventDefault(): void }) => {
    event.preventDefault();
    const page = await api<AdminProductPage>(`/api/v1/admin/products?q=${encodeURIComponent(query.trim())}&limit=10`);
    setResults(page.items.filter((p) => p.status !== "archived").map((p) => ({ id: p.id, title: p.title, status: p.status })));
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    setErrors({});
    try {
      await api(id ? `/api/v1/admin/collections/${id}` : "/api/v1/admin/collections", { method: id ? "PUT" : "POST", body: collectionBody(draft) });
      toast.info("Collection saved.");
      onClose(true);
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The collection could not be saved."));
    }
  };

  const onDragEnd = ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) return;
    const ids = draft.products.map((p) => p.id);
    set("products", arrayMove(draft.products, ids.indexOf(String(active.id)), ids.indexOf(String(over.id))));
  };

  const error = (key: string) => errors[key]?.[0];

  return (
    <form onSubmit={save} className="flex max-w-3xl flex-col gap-5">
      <h2 className="text-lg font-bold">{id ? `Edit ${initial.title}` : "New collection"}</h2>
      <TextInput label="Title" value={draft.title} onChange={(e) => set("title", e.target.value)} error={error("title")} maxLength={80} />
      <TextInput label="URL slug" value={draft.slug} onChange={(e) => set("slug", e.target.value)} error={error("slug")} hint="Leave empty to make one from the title. Shoppers see /collections/slug." />
      <fieldset className="flex gap-6 text-sm">
        <legend className="mb-2 font-semibold">Products</legend>
        <label className="flex items-center gap-2">
          <input type="radio" name="mode" checked={draft.isManual} onChange={() => set("isManual", true)} /> Hand-picked
        </label>
        <label className="flex items-center gap-2">
          <input type="radio" name="mode" checked={!draft.isManual} onChange={() => set("isManual", false)} /> Automatic, by rules
        </label>
      </fieldset>

      {draft.isManual ? (
        <div className="flex flex-col gap-3">
          {error("productIds") && <p className="text-sm text-sale">{error("productIds")}</p>}
          <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
            <SortableContext items={draft.products.map((p) => p.id)} strategy={verticalListSortingStrategy}>
              <ol aria-label="Products in order" className="flex flex-col gap-1">
                {draft.products.map((p, i) => (
                  <PickedProduct key={p.id} product={p} position={i + 1} onRemove={() => set("products", draft.products.filter((x) => x.id !== p.id))} />
                ))}
              </ol>
            </SortableContext>
          </DndContext>
          {draft.products.length === 0 && <p className="text-sm text-muted">No products yet. Find them below.</p>}
          <div className="flex flex-col gap-2 rounded-md border border-dashed border-line p-3">
            <div className="flex items-end gap-2">
              <div className="flex-1">
                <TextInput label="Find products" type="search" value={query} onChange={(e) => setQuery(e.target.value)} onKeyDown={(e) => e.key === "Enter" && find(e)} />
              </div>
              <Button onClick={find}>Search</Button>
            </div>
            <ul className="flex flex-col gap-1 text-sm">
              {results.map((p) => (
                <li key={p.id} className="flex items-center gap-2">
                  <span className="flex-1">{p.title}</span>
                  <StatusBadge status={p.status} label={p.status === "active" ? "Live" : undefined} />
                  <button type="button" className="underline disabled:opacity-40" disabled={draft.products.some((x) => x.id === p.id)} onClick={() => set("products", [...draft.products, p])}>
                    Add
                  </button>
                </li>
              ))}
            </ul>
          </div>
        </div>
      ) : (
        <div className="flex flex-col gap-4">
          {error("rules") && <p role="alert" className="text-sm text-sale">{error("rules")}</p>}
          <p className="text-sm text-muted">Live products that match every rule you fill in, newest first. Within a list, any one is enough.</p>
          <TextInput label="Tags (any of)" value={draft.tags} onChange={(e) => set("tags", e.target.value)} error={error("rules.tags")} hint="Separated by commas, e.g. linen, summer." />
          <fieldset className="flex flex-col gap-1">
            <legend className="text-sm font-semibold">Categories (any of, including those inside)</legend>
            <div className="flex max-h-40 flex-col gap-1 overflow-y-auto rounded-md border border-line p-2">
              {flattenCategories(categories).map(({ category, depth }) => (
                <label key={category.id} className="flex items-center gap-2 text-sm" style={{ paddingLeft: depth * 16 }}>
                  <input
                    type="checkbox"
                    checked={draft.categoryIds.includes(category.id)}
                    onChange={(e) => set("categoryIds", e.target.checked ? [...draft.categoryIds, category.id] : draft.categoryIds.filter((c) => c !== category.id))}
                  />
                  {category.name}
                </label>
              ))}
            </div>
            {error("rules.categoryIds") && <p className="text-xs text-sale">{error("rules.categoryIds")}</p>}
          </fieldset>
          <div className="grid gap-3 sm:grid-cols-3">
            <TextInput label="Lowest price (₹)" inputMode="decimal" value={draft.minPrice} onChange={(e) => set("minPrice", e.target.value)} error={error("rules.minPriceMinor")} />
            <TextInput label="Highest price (₹)" inputMode="decimal" value={draft.maxPrice} onChange={(e) => set("maxPrice", e.target.value)} error={error("rules.maxPriceMinor")} />
            <TextInput label="New in the last … days" inputMode="numeric" value={draft.newWithinDays} onChange={(e) => set("newWithinDays", e.target.value)} error={error("rules.newWithinDays")} />
          </div>
          {id && !initial.isManual && (
            <div className="text-sm">
              <p className="font-semibold">Matching now ({matched.length})</p>
              <ul className="ml-5 list-disc text-muted">
                {matched.slice(0, 20).map((p) => (
                  <li key={p.id}>{p.title}</li>
                ))}
              </ul>
            </div>
          )}
          {(draft.minPrice || draft.maxPrice) && (
            <p className="text-xs text-muted">
              Price range: {draft.minPrice ? rupees(toPaise(draft.minPrice)) : "any"} to {draft.maxPrice ? rupees(toPaise(draft.maxPrice)) : "any"}
            </p>
          )}
        </div>
      )}

      <div className="flex justify-end gap-2">
        <Button onClick={() => onClose(false)}>Cancel</Button>
        <Button type="submit" variant="primary">
          Save collection
        </Button>
      </div>
    </form>
  );
}

function PickedProduct({ product, position, onRemove }: { product: { id: string; title: string; status: string }; position: number; onRemove: () => void }) {
  const { attributes, listeners, setNodeRef, transform, transition } = useSortable({ id: product.id });
  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition }} className="flex items-center gap-2 rounded-md border border-line bg-background px-2 py-1.5 text-sm">
      <button type="button" className="cursor-grab px-1 text-muted" aria-label={`Move ${product.title}: drag, or press space and use the arrow keys`} {...attributes} {...listeners}>
        ⠿
      </button>
      <span className="w-6 text-muted">{position}</span>
      <span className="flex-1">{product.title}</span>
      {product.status !== "active" && <StatusBadge status={product.status} />}
      <button type="button" className="text-sale underline" onClick={onRemove} aria-label={`Remove ${product.title}`}>
        Remove
      </button>
    </li>
  );
}
