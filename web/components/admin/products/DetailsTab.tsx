"use client";

import { useState, type FormEvent } from "react";
import ReactMarkdown from "react-markdown";
import { api, ApiError } from "@/lib/api";
import { flattenCategories, type AdminProduct } from "@/lib/admin/types";
import { Button, FormSection, Select, TextArea, TextInput } from "../ui/Form";
import { useToast } from "../ui/Toasts";
import type { Reference } from "./ProductEditor";

type Form = {
  title: string;
  slug: string;
  description: string;
  productType: string;
  brandId: string;
  categoryIds: string[];
  attributes: Record<string, string>;
  modelInfo: string;
  sizeChartId: string;
  tags: string;
  seoTitle: string;
  seoDescription: string;
  hsnCode: string;
};

function initial(product: AdminProduct | null, reference: Reference): Form {
  return {
    title: product?.title ?? "",
    slug: product?.slug ?? "",
    description: product?.description ?? "",
    productType: product?.productType ?? reference.types[0]?.slug ?? "",
    brandId: product?.brandId ?? "",
    categoryIds: product?.categoryIds ?? [],
    attributes: product?.attributes ?? {},
    modelInfo: product?.modelInfo ?? "",
    sizeChartId: product?.sizeChartId ?? "",
    tags: product?.tags.join(", ") ?? "",
    seoTitle: product?.seoTitle ?? "",
    seoDescription: product?.seoDescription ?? "",
    hsnCode: product?.hsnCode ?? "",
  };
}

/** What the API's ProductDetailsInput expects. Blank optional fields are sent as null. */
export function toInput(form: Form) {
  const blank = (value: string) => (value.trim() === "" ? null : value.trim());
  return {
    title: form.title.trim(),
    slug: blank(form.slug),
    description: form.description,
    productType: form.productType,
    brandId: blank(form.brandId),
    categoryIds: form.categoryIds,
    attributes: Object.fromEntries(Object.entries(form.attributes).filter(([, v]) => v.trim() !== "")),
    modelInfo: blank(form.modelInfo),
    sizeChartId: blank(form.sizeChartId),
    tags: form.tags
      .split(",")
      .map((t) => t.trim())
      .filter(Boolean),
    seoTitle: blank(form.seoTitle),
    seoDescription: blank(form.seoDescription),
    hsnCode: blank(form.hsnCode),
  };
}

/** The Details tab: title, slug, Markdown description with preview, type and its attribute form, category, brand, size chart, tags, SEO. */
export function DetailsTab({ product, reference, onSaved }: { product: AdminProduct | null; reference: Reference; onSaved: (product: AdminProduct, created: boolean) => void }) {
  const toast = useToast();
  const [form, setForm] = useState<Form>(() => initial(product, reference));
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [preview, setPreview] = useState(false);
  const [saving, setSaving] = useState(false);
  const type = reference.types.find((t) => t.slug === form.productType);
  const set = <K extends keyof Form>(key: K, value: Form[K]) => setForm((f) => ({ ...f, [key]: value }));
  const error = (key: string) => errors[key]?.[0];

  const save = async (event: FormEvent) => {
    event.preventDefault();
    setSaving(true);
    setErrors({});
    try {
      const saved = product
        ? await api<AdminProduct>(`/api/v1/admin/products/${product.id}`, { method: "PUT", body: toInput(form) })
        : await api<AdminProduct>("/api/v1/admin/products", { method: "POST", body: toInput(form) });
      toast.info(product ? "Details saved." : "Product created. Add colours and photos next.");
      setForm(initial(saved, reference));
      onSaved(saved, !product);
    } catch (e) {
      if (e instanceof ApiError && e.problem.errors) {
        setErrors(e.problem.errors);
        toast.error("Check the highlighted fields.");
      } else {
        toast.error(e instanceof ApiError ? e.message : "The product could not be saved.");
      }
    } finally {
      setSaving(false);
    }
  };

  return (
    <form onSubmit={save} className="flex max-w-3xl flex-col gap-5" noValidate>
      <FormSection title="Basics">
        <TextInput label="Title" value={form.title} onChange={(e) => set("title", e.target.value)} error={error("title")} required maxLength={200} />
        <TextInput label="URL slug" value={form.slug} onChange={(e) => set("slug", e.target.value)} error={error("slug")} hint="Leave empty to make one from the title." />
        <div className="flex flex-col gap-1">
          <div className="flex items-center justify-between">
            <span className="text-sm font-semibold">Description</span>
            <button type="button" className="text-sm underline" onClick={() => setPreview((p) => !p)} aria-pressed={preview}>
              {preview ? "Edit" : "Preview"}
            </button>
          </div>
          {preview ? (
            <div className="prose-sm min-h-24 rounded-md border border-line px-3 py-2 text-sm [&_a]:underline [&_li]:ml-5 [&_li]:list-disc [&_p]:mb-2" data-testid="description-preview">
              {form.description.trim() ? <ReactMarkdown>{form.description}</ReactMarkdown> : <p className="text-muted">Nothing to preview yet.</p>}
            </div>
          ) : (
            <TextArea label="Description (Markdown)" value={form.description} onChange={(e) => set("description", e.target.value)} error={error("description")} rows={8} hint="**bold**, *italic*, lists with -, links with [text](url)." />
          )}
        </div>
      </FormSection>

      <FormSection title="Type and attributes">
        <Select
          label="Product type"
          value={form.productType}
          onChange={(e) => set("productType", e.target.value)}
          error={error("productType")}
          options={reference.types.map((t) => ({ value: t.slug, label: t.name }))}
          disabled={Boolean(product && product.variants.length > 0)}
          hint={product && product.variants.length > 0 ? "The type sets the sizes, so it cannot change once sizes exist." : undefined}
        />
        {type?.attributeSchema.fields.map((field) =>
          field.type === "select" ? (
            <Select
              key={field.key}
              label={`${field.label}${field.required ? "" : " (optional)"}`}
              value={form.attributes[field.key] ?? ""}
              onChange={(e) => set("attributes", { ...form.attributes, [field.key]: e.target.value })}
              error={error(`attributes.${field.key}`)}
              placeholder="Choose…"
              options={field.options.map((o) => ({ value: o, label: o }))}
            />
          ) : (
            <TextInput
              key={field.key}
              label={`${field.label}${field.required ? "" : " (optional)"}`}
              value={form.attributes[field.key] ?? ""}
              onChange={(e) => set("attributes", { ...form.attributes, [field.key]: e.target.value })}
              error={error(`attributes.${field.key}`)}
            />
          ),
        )}
        <TextInput label="Model info (optional)" value={form.modelInfo} onChange={(e) => set("modelInfo", e.target.value)} error={error("modelInfo")} hint={`For example: Model is 6'0", wears M.`} />
      </FormSection>

      <FormSection title="Where it appears">
        <fieldset className="flex flex-col gap-1">
          <legend className="text-sm font-semibold">Categories</legend>
          <div className="flex max-h-48 flex-col gap-1 overflow-y-auto rounded-md border border-line p-2">
            {flattenCategories(reference.categories).map(({ category, depth }) => (
              <label key={category.id} className="flex items-center gap-2 text-sm" style={{ paddingLeft: depth * 16 }}>
                <input
                  type="checkbox"
                  checked={form.categoryIds.includes(category.id)}
                  onChange={(e) => set("categoryIds", e.target.checked ? [...form.categoryIds, category.id] : form.categoryIds.filter((c) => c !== category.id))}
                />
                {category.name}
              </label>
            ))}
            {reference.categories.length === 0 && <p className="text-sm text-muted">No categories yet: add them under Collections.</p>}
          </div>
          {error("categoryIds") && <p className="text-xs text-sale">{error("categoryIds")}</p>}
        </fieldset>
        <Select label="Brand (optional)" value={form.brandId} onChange={(e) => set("brandId", e.target.value)} error={error("brandId")} placeholder="No brand" options={reference.brands.map((b) => ({ value: b.id, label: b.name }))} />
        <Select
          label={type?.requiresSizeChart ? "Size chart (needed to publish)" : "Size chart (optional)"}
          value={form.sizeChartId}
          onChange={(e) => set("sizeChartId", e.target.value)}
          error={error("sizeChartId")}
          placeholder="No size chart"
          options={reference.sizeCharts.map((c) => ({ value: c.id, label: c.name }))}
        />
        <TextInput label="Tags (optional)" value={form.tags} onChange={(e) => set("tags", e.target.value)} error={error("tags")} hint="Separated by commas, e.g. linen, summer. Collections can use them." />
      </FormSection>

      <FormSection title="Search engines">
        <TextInput label="SEO title (optional)" value={form.seoTitle} onChange={(e) => set("seoTitle", e.target.value)} error={error("seoTitle")} maxLength={120} />
        <TextArea label="SEO description (optional)" value={form.seoDescription} onChange={(e) => set("seoDescription", e.target.value)} error={error("seoDescription")} maxLength={320} rows={3} />
        <TextInput label="HSN code (optional)" value={form.hsnCode} onChange={(e) => set("hsnCode", e.target.value)} error={error("hsnCode")} hint={type ? `Leave empty to use the type's ${type.hsnCode || "code"}.` : undefined} />
      </FormSection>

      <div className="sticky bottom-0 flex justify-end gap-2 border-t border-line bg-background py-3">
        <Button type="submit" variant="primary" disabled={saving}>
          {saving ? "Saving…" : product ? "Save details" : "Create product"}
        </Button>
      </div>
    </form>
  );
}
