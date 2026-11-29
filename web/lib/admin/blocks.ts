/**
 * Page-builder blocks as the admin API stores them (content.pages): {id, type, data, startsAt, endsAt}. The data of each type
 * is checked by the API (see PageBlocks in the Content module); these are the editor's defaults and helpers.
 */

export type HeroSlide = { desktopImageKey: string; mobileImageKey: string; alt: string; headline?: string | null; subheadline?: string | null; ctaLabel?: string | null; href: string };
export type GridItem = { imageKey: string; alt: string; caption?: string | null; href?: string | null };

export type BlockData = {
  hero: { slides: HeroSlide[] };
  category_tiles: { title?: string | null; categoryIds: string[] };
  product_rail: { title: string; collectionId: string; limit: number };
  looks_rail: { title: string; limit: number };
  offer_strip: { text: string; href?: string | null };
  image_grid: { title?: string | null; columns: number; items: GridItem[] };
  text: { title?: string | null; markdown: string };
};

export type BlockType = keyof BlockData;

export type Block = { [T in BlockType]: { id: string; type: T; data: BlockData[T]; startsAt: string | null; endsAt: string | null } }[BlockType];

export const BLOCK_LABELS: Record<BlockType, string> = {
  hero: "Hero banner",
  category_tiles: "Category tiles",
  product_rail: "Product rail",
  looks_rail: "Looks rail",
  offer_strip: "Offer strip",
  image_grid: "Image grid",
  text: "Text",
};

export const emptySlide = (): HeroSlide => ({ desktopImageKey: "", mobileImageKey: "", alt: "", headline: "", href: "" });

/** A random UUID for a new block (crypto.randomUUID needs HTTPS or localhost, so build one from random bytes otherwise). */
export function newBlockId(): string {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

export function newBlock(type: BlockType, id: string): Block {
  const base = { id, startsAt: null, endsAt: null };
  switch (type) {
    case "hero":
      return { ...base, type, data: { slides: [emptySlide()] } };
    case "category_tiles":
      return { ...base, type, data: { title: "", categoryIds: [] } };
    case "product_rail":
      return { ...base, type, data: { title: "New drops", collectionId: "", limit: 12 } };
    case "looks_rail":
      return { ...base, type, data: { title: "Shop the look", limit: 6 } };
    case "offer_strip":
      return { ...base, type, data: { text: "", href: "" } };
    case "image_grid":
      return { ...base, type, data: { title: "", columns: 2, items: [{ imageKey: "", alt: "" }] } };
    case "text":
      return { ...base, type, data: { title: "", markdown: "" } };
  }
}

/** A short description of a block for its collapsed header and the preview. */
export function summary(block: Block): string {
  switch (block.type) {
    case "hero":
      return `${block.data.slides.length} slide${block.data.slides.length === 1 ? "" : "s"}${block.data.slides[0]?.headline ? `: ${block.data.slides[0].headline}` : ""}`;
    case "category_tiles":
      return `${block.data.categoryIds.length} categories`;
    case "product_rail":
    case "looks_rail":
      return block.data.title;
    case "offer_strip":
      return block.data.text;
    case "image_grid":
      return `${block.data.items.length} images in ${block.data.columns} columns`;
    case "text":
      return block.data.title || firstLine(block.data.markdown);
  }
}

/** The first line of Markdown without its heading marks, cut to 60 characters. */
export function firstLine(markdown: string): string {
  const line =
    markdown
      .split("\n")
      .map((l) => l.replace(/^#+\s*/, "").trim())
      .find((l) => l.length > 0) ?? "";
  return line.length > 60 ? `${line.slice(0, 59)}…` : line;
}

/** "2026-12-01T09:30" in the browser's time zone, for <input type="datetime-local">. */
export function toLocalInput(iso: string | null): string {
  if (!iso) return "";
  const date = new Date(iso);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

/** The datetime-local value as an ISO time (UTC); null when empty. */
export function fromLocalInput(value: string): string | null {
  return value ? new Date(value).toISOString() : null;
}

/** Where a block is in its schedule at <paramref name="now"/>. */
export function scheduleState(block: Pick<Block, "startsAt" | "endsAt">, now: Date): "always" | "scheduled" | "showing" | "ended" {
  if (!block.startsAt && !block.endsAt) return "always";
  if (block.endsAt && new Date(block.endsAt) <= now) return "ended";
  if (block.startsAt && new Date(block.startsAt) > now) return "scheduled";
  return "showing";
}

/** Errors for one block, with the "blocks[i]." prefix removed ("data.slides[0].href": [...]). */
export function blockErrors(errors: Record<string, string[]>, index: number): [string, string][] {
  const prefix = `blocks[${index}]`;
  return Object.entries(errors)
    .filter(([key]) => key === prefix || key.startsWith(`${prefix}.`))
    .map(([key, messages]) => [key.slice(prefix.length + 1) || "block", messages[0]]);
}
