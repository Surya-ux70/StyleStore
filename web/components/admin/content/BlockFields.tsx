"use client";

import { useState } from "react";
import ReactMarkdown from "react-markdown";
import { emptySlide, type Block, type BlockData, type GridItem, type HeroSlide } from "@/lib/admin/blocks";
import { flattenCategories, type AdminCategory } from "@/lib/admin/types";
import { mediaUrl } from "@/lib/media";
import { MediaPicker } from "../media/MediaPicker";
import { Button, Select, TextArea, TextInput } from "../ui/Form";

export type Choices = { categories: AdminCategory[]; collections: { id: string; title: string }[] };

type Picking = { label: string; crop?: "desktop" | "mobile"; sizes: string[]; purposes: ("banner" | "look" | "article")[]; apply: (key: string) => void };

function ImageField({ label, value, error, onPick }: { label: string; value: string; error?: string; onPick: () => void }) {
  return (
    <div className="flex flex-col gap-1">
      <span className="text-sm font-semibold">{label}</span>
      <div className="flex items-center gap-3">
        {/* The chosen photo's own size; a preview only. */}
        {/* eslint-disable-next-line @next/next/no-img-element */}
        {value ? <img src={mediaUrl(value)} alt="" className="h-16 w-24 rounded object-cover" /> : <span className="flex h-16 w-24 items-center justify-center rounded bg-neutral-100 text-xs text-muted">None</span>}
        <Button onClick={onPick}>{value ? "Change" : "Choose"}</Button>
      </div>
      {error && <p className="text-xs text-sale">{error}</p>}
    </div>
  );
}

/** A Markdown text block (about and policy pages) with a preview of what the store shows. */
function TextBlockFields({ data, err, onChange }: { data: BlockData["text"]; err: (path: string) => string | undefined; onChange: (data: BlockData["text"]) => void }) {
  const [previewing, setPreviewing] = useState(false);
  return (
    <div className="flex flex-col gap-3">
      <TextInput label="Heading (optional)" value={data.title ?? ""} onChange={(e) => onChange({ ...data, title: e.target.value })} error={err("title")} maxLength={80} />
      <div className="flex gap-2" role="group" aria-label="Text view">
        <Button aria-pressed={!previewing} onClick={() => setPreviewing(false)}>
          Write
        </Button>
        <Button aria-pressed={previewing} onClick={() => setPreviewing(true)}>
          Preview
        </Button>
      </div>
      {previewing ? (
        <div className="rounded-md border border-line p-3 text-sm [&_a]:underline [&_h2]:mb-2 [&_h2]:text-lg [&_h2]:font-bold [&_h3]:font-semibold [&_li]:ml-5 [&_li]:list-disc [&_p]:mb-2" data-testid="text-preview">{data.markdown.trim() ? <ReactMarkdown>{data.markdown}</ReactMarkdown> : <p className="text-muted">Nothing to preview yet.</p>}</div>
      ) : (
        <TextArea
          label="Text"
          rows={12}
          value={data.markdown}
          onChange={(e) => onChange({ ...data, markdown: e.target.value })}
          error={err("markdown")}
          maxLength={20000}
          hint="Markdown: ## Heading, **bold**, - list item, [link text](/collections/shirts). Replace anything in [brackets]."
        />
      )}
    </div>
  );
}

/** The fields of one block, by type. <paramref name="errors"/> are this block's API messages keyed like "data.slides[0].href". */
export function BlockFields({ block, choices, errors, onChange }: { block: Block; choices: Choices; errors: Record<string, string>; onChange: (data: Block["data"]) => void }) {
  const [picking, setPicking] = useState<Picking | null>(null);
  const err = (path: string) => errors[`data.${path}`];

  let fields: React.ReactNode;
  switch (block.type) {
    case "hero": {
      const data = block.data;
      const setSlide = (i: number, change: Partial<HeroSlide>) => onChange({ slides: data.slides.map((s, j) => (j === i ? { ...s, ...change } : s)) } satisfies BlockData["hero"]);
      fields = (
        <div className="flex flex-col gap-4">
          {err("slides") && <p className="text-xs text-sale">{err("slides")}</p>}
          {data.slides.map((slide, i) => (
            <fieldset key={i} className="flex flex-col gap-3 rounded-md border border-line p-3">
              <legend className="px-1 text-sm font-semibold">Slide {i + 1}</legend>
              <div className="grid gap-3 sm:grid-cols-2">
                <ImageField label="Desktop image (16:9)" value={slide.desktopImageKey} error={err(`slides[${i}].desktopImageKey`)} onPick={() => setPicking({ label: "Desktop banner", crop: "desktop", sizes: ["large", "medium"], purposes: ["banner"], apply: (key) => setSlide(i, { desktopImageKey: key }) })} />
                <ImageField label="Mobile image (4:5)" value={slide.mobileImageKey} error={err(`slides[${i}].mobileImageKey`)} onPick={() => setPicking({ label: "Mobile banner", crop: "mobile", sizes: ["detail", "card2x"], purposes: ["banner"], apply: (key) => setSlide(i, { mobileImageKey: key }) })} />
              </div>
              <TextInput label="Alt text" value={slide.alt} onChange={(e) => setSlide(i, { alt: e.target.value })} error={err(`slides[${i}].alt`)} />
              <div className="grid gap-3 sm:grid-cols-2">
                <TextInput label="Headline (optional)" value={slide.headline ?? ""} onChange={(e) => setSlide(i, { headline: e.target.value })} error={err(`slides[${i}].headline`)} />
                <TextInput label="Subheadline (optional)" value={slide.subheadline ?? ""} onChange={(e) => setSlide(i, { subheadline: e.target.value })} error={err(`slides[${i}].subheadline`)} />
                <TextInput label="Button text (optional)" value={slide.ctaLabel ?? ""} onChange={(e) => setSlide(i, { ctaLabel: e.target.value })} error={err(`slides[${i}].ctaLabel`)} />
                <TextInput label="Link" value={slide.href} onChange={(e) => setSlide(i, { href: e.target.value })} error={err(`slides[${i}].href`)} placeholder="/collections/new-drops" />
              </div>
              {data.slides.length > 1 && (
                <button type="button" className="self-start text-sm text-sale underline" onClick={() => onChange({ slides: data.slides.filter((_, j) => j !== i) })}>
                  Remove slide
                </button>
              )}
            </fieldset>
          ))}
          {data.slides.length < 5 && (
            <div>
              <Button onClick={() => onChange({ slides: [...data.slides, emptySlide()] })}>Add slide</Button>
            </div>
          )}
        </div>
      );
      break;
    }
    case "category_tiles": {
      const data = block.data;
      fields = (
        <div className="flex flex-col gap-3">
          <TextInput label="Heading (optional)" value={data.title ?? ""} onChange={(e) => onChange({ ...data, title: e.target.value })} error={err("title")} />
          <fieldset className="flex flex-col gap-1">
            <legend className="text-sm font-semibold">Categories, in this order</legend>
            <div className="flex max-h-40 flex-col gap-1 overflow-y-auto rounded-md border border-line p-2">
              {flattenCategories(choices.categories).map(({ category, depth }) => (
                <label key={category.id} className="flex items-center gap-2 text-sm" style={{ paddingLeft: depth * 16 }}>
                  <input
                    type="checkbox"
                    checked={data.categoryIds.includes(category.id)}
                    onChange={(e) => onChange({ ...data, categoryIds: e.target.checked ? [...data.categoryIds, category.id] : data.categoryIds.filter((c) => c !== category.id) })}
                  />
                  {category.name}
                </label>
              ))}
            </div>
            {err("categoryIds") && <p className="text-xs text-sale">{err("categoryIds")}</p>}
          </fieldset>
        </div>
      );
      break;
    }
    case "product_rail": {
      const data = block.data;
      fields = (
        <div className="grid gap-3 sm:grid-cols-3">
          <TextInput label="Heading" value={data.title} onChange={(e) => onChange({ ...data, title: e.target.value })} error={err("title")} />
          <Select label="Collection" value={data.collectionId} onChange={(e) => onChange({ ...data, collectionId: e.target.value })} error={err("collectionId")} placeholder="Choose…" options={choices.collections.map((c) => ({ value: c.id, label: c.title }))} />
          <TextInput label="Products shown" type="number" min={4} max={24} value={data.limit} onChange={(e) => onChange({ ...data, limit: Number(e.target.value) })} error={err("limit")} />
        </div>
      );
      break;
    }
    case "looks_rail": {
      const data = block.data;
      fields = (
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="Heading" value={data.title} onChange={(e) => onChange({ ...data, title: e.target.value })} error={err("title")} />
          <TextInput label="Looks shown" type="number" min={2} max={12} value={data.limit} onChange={(e) => onChange({ ...data, limit: Number(e.target.value) })} error={err("limit")} hint="Looks are added in M7; until then the rail stays empty." />
        </div>
      );
      break;
    }
    case "offer_strip": {
      const data = block.data;
      fields = (
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="Text" value={data.text} onChange={(e) => onChange({ ...data, text: e.target.value })} error={err("text")} maxLength={120} />
          <TextInput label="Link (optional)" value={data.href ?? ""} onChange={(e) => onChange({ ...data, href: e.target.value })} error={err("href")} />
        </div>
      );
      break;
    }
    case "text": {
      const data = block.data;
      fields = <TextBlockFields data={data} err={err} onChange={onChange} />;
      break;
    }
    case "image_grid": {
      const data = block.data;
      const setItem = (i: number, change: Partial<GridItem>) => onChange({ ...data, items: data.items.map((it, j) => (j === i ? { ...it, ...change } : it)) });
      fields = (
        <div className="flex flex-col gap-3">
          <div className="grid gap-3 sm:grid-cols-2">
            <TextInput label="Heading (optional)" value={data.title ?? ""} onChange={(e) => onChange({ ...data, title: e.target.value })} error={err("title")} />
            <Select label="Columns" value={String(data.columns)} onChange={(e) => onChange({ ...data, columns: Number(e.target.value) })} error={err("columns")} options={["2", "3", "4"].map((c) => ({ value: c, label: c }))} />
          </div>
          {err("items") && <p className="text-xs text-sale">{err("items")}</p>}
          {data.items.map((item, i) => (
            <fieldset key={i} className="grid gap-3 rounded-md border border-line p-3 sm:grid-cols-2">
              <legend className="px-1 text-sm font-semibold">Image {i + 1}</legend>
              <ImageField label="Photo" value={item.imageKey} error={err(`items[${i}].imageKey`)} onPick={() => setPicking({ label: "Grid photo", sizes: ["card2x", "medium", "detail"], purposes: ["banner", "look", "article"], apply: (key) => setItem(i, { imageKey: key }) })} />
              <div className="flex flex-col gap-2">
                <TextInput label="Alt text" value={item.alt} onChange={(e) => setItem(i, { alt: e.target.value })} error={err(`items[${i}].alt`)} />
                <TextInput label="Caption (optional)" value={item.caption ?? ""} onChange={(e) => setItem(i, { caption: e.target.value })} error={err(`items[${i}].caption`)} />
                <TextInput label="Link (optional)" value={item.href ?? ""} onChange={(e) => setItem(i, { href: e.target.value })} error={err(`items[${i}].href`)} />
              </div>
              {data.items.length > 1 && (
                <button type="button" className="self-start text-sm text-sale underline" onClick={() => onChange({ ...data, items: data.items.filter((_, j) => j !== i) })}>
                  Remove image
                </button>
              )}
            </fieldset>
          ))}
          {data.items.length < 8 && (
            <div>
              <Button onClick={() => onChange({ ...data, items: [...data.items, { imageKey: "", alt: "" }] })}>Add image</Button>
            </div>
          )}
        </div>
      );
      break;
    }
  }

  return (
    <>
      {fields}
      {picking && (
        <MediaPicker
          title={`Choose: ${picking.label}`}
          purposes={picking.purposes}
          crop={picking.crop}
          sizes={picking.sizes}
          onClose={() => setPicking(null)}
          onPick={(key) => {
            picking.apply(key);
            setPicking(null);
          }}
        />
      )}
    </>
  );
}
