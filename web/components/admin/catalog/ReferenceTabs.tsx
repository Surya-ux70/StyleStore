"use client";

import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import type { AdminBrand, AdminProductType, AdminSizeChart, AttributeField } from "@/lib/admin/types";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, Checkbox, TextArea, TextInput } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

/** Loads a list and offers reload; shared by the reference-data tabs. */
function useList<T>(path: string) {
  const [items, setItems] = useState<T[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [reload, setReload] = useState(0);
  useEffect(() => {
    api<T[]>(path).then(setItems, (e: unknown) => setError(firstProblem(e, "The list could not be loaded.")));
  }, [path, reload]);
  return { items, error, reload: () => setReload((n) => n + 1) };
}

function useDelete(reload: () => void) {
  const toast = useToast();
  const confirm = useConfirm();
  return async (path: string, name: string) => {
    if (!(await confirm({ title: `Delete ${name}?`, confirmLabel: "Delete", danger: true }))) return;
    try {
      await api(path, { method: "DELETE" });
      toast.info(`${name} deleted.`);
      reload();
    } catch (e) {
      toast.error(firstProblem(e, "It could not be deleted."));
    }
  };
}

// ---------- Brands ----------

export function BrandsTab() {
  const toast = useToast();
  const { items, error, reload } = useList<AdminBrand>("/api/v1/admin/brands");
  const remove = useDelete(reload);
  const [editing, setEditing] = useState<AdminBrand | "new" | null>(null);
  const [form, setForm] = useState({ name: "", slug: "", story: "" });
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  if (error) return <ErrorState message={error} />;
  if (!items) return <Loading />;

  const open = (brand: AdminBrand | "new") => {
    setErrors({});
    setEditing(brand);
    setForm(brand === "new" ? { name: "", slug: "", story: "" } : { name: brand.name, slug: brand.slug, story: brand.story ?? "" });
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    try {
      const isNew = editing === "new";
      await api(isNew ? "/api/v1/admin/brands" : `/api/v1/admin/brands/${(editing as AdminBrand).id}`, { method: isNew ? "POST" : "PUT", body: { name: form.name, slug: form.slug || null, story: form.story || null } });
      toast.info("Brand saved.");
      setEditing(null);
      reload();
    } catch (e) {
      setErrors(fieldErrors(e));
    }
  };

  return (
    <div className="flex max-w-3xl flex-col gap-4">
      {editing ? (
        <form onSubmit={save} className="flex flex-col gap-3 rounded-lg border border-line p-4">
          <TextInput label="Name" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} error={errors.name?.[0]} />
          <TextInput label="Slug" value={form.slug} onChange={(e) => setForm({ ...form, slug: e.target.value })} error={errors.slug?.[0]} hint="Leave empty to make one from the name." />
          <TextArea label="Story (optional)" value={form.story} onChange={(e) => setForm({ ...form, story: e.target.value })} error={errors.story?.[0]} rows={3} />
          <div className="flex justify-end gap-2">
            <Button onClick={() => setEditing(null)}>Cancel</Button>
            <Button type="submit" variant="primary">
              Save brand
            </Button>
          </div>
        </form>
      ) : (
        <div>
          <Button variant="primary" onClick={() => open("new")}>
            New brand
          </Button>
        </div>
      )}
      {items.length === 0 ? (
        <EmptyState title="No brands yet" />
      ) : (
        <ul className="divide-y divide-line rounded-lg border border-line">
          {items.map((b) => (
            <li key={b.id} className="flex items-center gap-3 px-4 py-3 text-sm">
              <span className="flex-1 font-semibold">{b.name}</span>
              <span className="text-muted">{b.productCount} products</span>
              <button type="button" className="underline" onClick={() => open(b)}>
                Edit
              </button>
              <button type="button" className="text-sale underline" onClick={() => remove(`/api/v1/admin/brands/${b.id}`, b.name)}>
                Delete
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

// ---------- Size charts ----------

type ChartDraft = { name: string; sizes: string[]; keys: string[]; values: Record<string, Record<string, string>> };

export function chartDraft(chart?: AdminSizeChart): ChartDraft {
  if (!chart) return { name: "", sizes: ["S", "M", "L"], keys: ["chest_cm", "length_cm"], values: {} };
  const sizes = Object.keys(chart.measurements);
  const keys = [...new Set(sizes.flatMap((s) => Object.keys(chart.measurements[s])))];
  return { name: chart.name, sizes, keys, values: Object.fromEntries(sizes.map((s) => [s, Object.fromEntries(keys.map((k) => [k, String(chart.measurements[s][k] ?? "")]))])) };
}

/** The measurements object the API wants: {"M": {"chest_cm": 100}}. */
export function chartBody(draft: ChartDraft) {
  return {
    name: draft.name.trim(),
    measurements: Object.fromEntries(draft.sizes.map((s) => [s, Object.fromEntries(draft.keys.map((k) => [k, Number(draft.values[s]?.[k] ?? "")]))])),
  };
}

export function SizeChartsTab() {
  const toast = useToast();
  const { items, error, reload } = useList<AdminSizeChart>("/api/v1/admin/size-charts");
  const remove = useDelete(reload);
  const [editing, setEditing] = useState<{ id: string | null; draft: ChartDraft } | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [newSize, setNewSize] = useState("");
  const [newKey, setNewKey] = useState("");

  if (error) return <ErrorState message={error} />;
  if (!items) return <Loading />;

  const update = (draft: ChartDraft) => setEditing((e) => (e ? { ...e, draft } : e));

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!editing) return;
    try {
      await api(editing.id ? `/api/v1/admin/size-charts/${editing.id}` : "/api/v1/admin/size-charts", { method: editing.id ? "PUT" : "POST", body: chartBody(editing.draft) });
      toast.info("Size chart saved.");
      setEditing(null);
      reload();
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The size chart could not be saved."));
    }
  };

  if (editing) {
    const d = editing.draft;
    return (
      <form onSubmit={save} className="flex max-w-4xl flex-col gap-4">
        <TextInput label="Name" value={d.name} onChange={(e) => update({ ...d, name: e.target.value })} error={errors.name?.[0]} />
        {errors.measurements && <p className="text-sm text-sale">{errors.measurements[0]}</p>}
        <div className="overflow-x-auto">
          <table className="text-sm">
            <caption className="sr-only">Measurements per size</caption>
            <thead>
              <tr>
                <th scope="col" className="px-2 py-1 text-left">Size</th>
                {d.keys.map((k) => (
                  <th key={k} scope="col" className="px-2 py-1 text-left font-mono text-xs">
                    {k}{" "}
                    <button type="button" aria-label={`Remove ${k}`} className="text-sale" onClick={() => update({ ...d, keys: d.keys.filter((x) => x !== k) })}>
                      ×
                    </button>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {d.sizes.map((s) => (
                <tr key={s}>
                  <th scope="row" className="px-2 py-1 text-left">
                    {s}{" "}
                    <button type="button" aria-label={`Remove size ${s}`} className="text-sale" onClick={() => update({ ...d, sizes: d.sizes.filter((x) => x !== s) })}>
                      ×
                    </button>
                  </th>
                  {d.keys.map((k) => (
                    <td key={k} className="px-2 py-1">
                      <input
                        aria-label={`${s} ${k}`}
                        inputMode="decimal"
                        value={d.values[s]?.[k] ?? ""}
                        onChange={(e) => update({ ...d, values: { ...d.values, [s]: { ...d.values[s], [k]: e.target.value } } })}
                        className={`w-20 rounded border px-2 py-1 ${errors[`measurements.${s}.${k}`] ? "border-sale" : "border-line"}`}
                      />
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="flex flex-wrap items-end gap-3">
          <TextInput label="Add a size" value={newSize} onChange={(e) => setNewSize(e.target.value)} />
          <Button onClick={() => { if (newSize.trim() && !d.sizes.includes(newSize.trim())) update({ ...d, sizes: [...d.sizes, newSize.trim()] }); setNewSize(""); }}>Add size</Button>
          <TextInput label="Add a measurement" value={newKey} onChange={(e) => setNewKey(e.target.value)} hint="Lower case with a unit, e.g. sleeve_cm" />
          <Button onClick={() => { const k = newKey.trim().toLowerCase(); if (k && !d.keys.includes(k)) update({ ...d, keys: [...d.keys, k] }); setNewKey(""); }}>Add measurement</Button>
        </div>
        <div className="flex justify-end gap-2">
          <Button onClick={() => setEditing(null)}>Cancel</Button>
          <Button type="submit" variant="primary">
            Save size chart
          </Button>
        </div>
      </form>
    );
  }

  return (
    <div className="flex max-w-3xl flex-col gap-4">
      <div>
        <Button variant="primary" onClick={() => { setErrors({}); setEditing({ id: null, draft: chartDraft() }); }}>
          New size chart
        </Button>
      </div>
      {items.length === 0 ? (
        <EmptyState title="No size charts yet">Shirts, T-shirts, jeans, trousers and jackets need one before they can be published.</EmptyState>
      ) : (
        <ul className="divide-y divide-line rounded-lg border border-line">
          {items.map((c) => (
            <li key={c.id} className="flex items-center gap-3 px-4 py-3 text-sm">
              <span className="flex-1 font-semibold">{c.name}</span>
              <span className="text-muted">{Object.keys(c.measurements).length} sizes · {c.productCount} products</span>
              <button type="button" className="underline" onClick={() => { setErrors({}); setEditing({ id: c.id, draft: chartDraft(c) }); }}>
                Edit
              </button>
              <button type="button" className="text-sale underline" onClick={() => remove(`/api/v1/admin/size-charts/${c.id}`, c.name)}>
                Delete
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

// ---------- Product types ----------

type FieldDraft = { key: string; label: string; type: "text" | "select"; options: string; required: boolean };
type TypeDraft = { slug: string; name: string; sizes: string; requiresSizeChart: boolean; hsnCode: string; sortOrder: string; fields: FieldDraft[] };

export function typeDraft(t?: AdminProductType): TypeDraft {
  return {
    slug: t?.slug ?? "",
    name: t?.name ?? "",
    sizes: t?.sizes.join(", ") ?? "",
    requiresSizeChart: t?.requiresSizeChart ?? false,
    hsnCode: t?.hsnCode ?? "",
    sortOrder: String(t?.sortOrder ?? 0),
    fields: t?.attributeSchema.fields.map((f) => ({ ...f, options: f.options.join(", ") })) ?? [],
  };
}

export function typeBody(d: TypeDraft) {
  return {
    slug: d.slug.trim() || null,
    name: d.name.trim(),
    sizes: d.sizes.split(",").map((s) => s.trim()).filter(Boolean),
    requiresSizeChart: d.requiresSizeChart,
    hsnCode: d.hsnCode.trim(),
    sortOrder: Number(d.sortOrder) || 0,
    attributeSchema: {
      fields: d.fields.map((f): AttributeField => ({ key: f.key.trim(), label: f.label.trim(), type: f.type, options: f.type === "select" ? f.options.split(",").map((o) => o.trim()).filter(Boolean) : [], required: f.required })),
    },
  };
}

export function ProductTypesTab() {
  const toast = useToast();
  const { items, error, reload } = useList<AdminProductType>("/api/v1/admin/product-types");
  const remove = useDelete(reload);
  const [editing, setEditing] = useState<{ type: AdminProductType | null; draft: TypeDraft } | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  if (error) return <ErrorState message={error} />;
  if (!items) return <Loading />;

  const update = (draft: TypeDraft) => setEditing((e) => (e ? { ...e, draft } : e));
  const setField = (i: number, change: Partial<FieldDraft>) => editing && update({ ...editing.draft, fields: editing.draft.fields.map((f, j) => (j === i ? { ...f, ...change } : f)) });

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!editing) return;
    try {
      await api(editing.type ? `/api/v1/admin/product-types/${editing.type.id}` : "/api/v1/admin/product-types", { method: editing.type ? "PUT" : "POST", body: typeBody(editing.draft) });
      toast.info("Product type saved.");
      setEditing(null);
      reload();
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The product type could not be saved."));
    }
  };

  if (editing) {
    const d = editing.draft;
    const inUse = (editing.type?.productCount ?? 0) > 0;
    return (
      <form onSubmit={save} className="flex max-w-3xl flex-col gap-4">
        <TextInput label="Name" value={d.name} onChange={(e) => update({ ...d, name: e.target.value })} error={errors.name?.[0]} />
        <TextInput label="Slug" value={d.slug} onChange={(e) => update({ ...d, slug: e.target.value })} error={errors.slug?.[0]} disabled={inUse} hint={inUse ? "Products use this type, so its slug stays." : "Leave empty to make one from the name."} />
        <TextInput label="Sizes, in order" value={d.sizes} onChange={(e) => update({ ...d, sizes: e.target.value })} error={errors.sizes?.[0]} hint="Separated by commas, e.g. S, M, L, XL or 30, 32, 34." />
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="HSN code" value={d.hsnCode} onChange={(e) => update({ ...d, hsnCode: e.target.value })} error={errors.hsnCode?.[0]} />
          <TextInput label="Sort order" inputMode="numeric" value={d.sortOrder} onChange={(e) => update({ ...d, sortOrder: e.target.value })} />
        </div>
        <Checkbox label="Needs a size chart to be published" checked={d.requiresSizeChart} onChange={(e) => update({ ...d, requiresSizeChart: e.target.checked })} />
        <fieldset className="flex flex-col gap-2">
          <legend className="text-sm font-semibold">Attribute fields (the product editor asks for these)</legend>
          {d.fields.map((f, i) => (
            <div key={i} className="grid grid-cols-2 gap-2 rounded-md border border-line p-2 sm:grid-cols-6">
              <input aria-label={`Field ${i + 1} key`} placeholder="key" value={f.key} onChange={(e) => setField(i, { key: e.target.value })} className={`rounded border px-2 py-1 font-mono text-xs ${errors[`attributeSchema.fields[${i}].key`] ? "border-sale" : "border-line"}`} />
              <input aria-label={`Field ${i + 1} label`} placeholder="Label" value={f.label} onChange={(e) => setField(i, { label: e.target.value })} className="rounded border border-line px-2 py-1 text-sm" />
              <select aria-label={`Field ${i + 1} type`} value={f.type} onChange={(e) => setField(i, { type: e.target.value as "text" | "select" })} className="rounded border border-line bg-background px-2 py-1 text-sm">
                <option value="select">Choice</option>
                <option value="text">Text</option>
              </select>
              <input aria-label={`Field ${i + 1} options`} placeholder="Options, comma separated" disabled={f.type !== "select"} value={f.options} onChange={(e) => setField(i, { options: e.target.value })} className={`col-span-2 rounded border px-2 py-1 text-sm ${errors[`attributeSchema.fields[${i}].options`] ? "border-sale" : "border-line"}`} />
              <div className="flex items-center justify-between gap-2 text-sm">
                <label className="flex items-center gap-1">
                  <input type="checkbox" checked={f.required} onChange={(e) => setField(i, { required: e.target.checked })} /> Required
                </label>
                <button type="button" className="text-sale" aria-label={`Remove field ${i + 1}`} onClick={() => update({ ...d, fields: d.fields.filter((_, j) => j !== i) })}>
                  ×
                </button>
              </div>
            </div>
          ))}
          <div>
            <Button onClick={() => update({ ...d, fields: [...d.fields, { key: "", label: "", type: "select", options: "", required: false }] })}>Add field</Button>
          </div>
        </fieldset>
        <div className="flex justify-end gap-2">
          <Button onClick={() => setEditing(null)}>Cancel</Button>
          <Button type="submit" variant="primary">
            Save product type
          </Button>
        </div>
      </form>
    );
  }

  return (
    <div className="flex max-w-3xl flex-col gap-4">
      <div>
        <Button variant="primary" onClick={() => { setErrors({}); setEditing({ type: null, draft: typeDraft() }); }}>
          New product type
        </Button>
      </div>
      <ul className="divide-y divide-line rounded-lg border border-line">
        {items.map((t) => (
          <li key={t.id} className="flex items-center gap-3 px-4 py-3 text-sm">
            <span className="flex-1">
              <span className="font-semibold">{t.name}</span> <span className="text-muted">{t.sizes.join(" · ")}</span>
            </span>
            <span className="text-muted">{t.productCount} products</span>
            <button type="button" className="underline" onClick={() => { setErrors({}); setEditing({ type: t, draft: typeDraft(t) }); }}>
              Edit
            </button>
            <button type="button" className="text-sale underline" onClick={() => remove(`/api/v1/admin/product-types/${t.id}`, t.name)}>
              Delete
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}
