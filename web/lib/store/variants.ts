/**
 * Choosing a colour and size: joins the static product data (colours, sizes, variants) with live availability (price and
 * stock per variant), in the product's own size order.
 */

import type { Availability, DetailColour, ProductDetail, StockState } from "./types";

export type SizeOption = {
  size: string;
  /** Null when this colour is not made in this size. */
  variantId: string | null;
  stock: StockState;
  left: number | null;
  priceMinor: number | null;
  compareAtMinor: number | null;
};

/** The sizes of one colour, in the product's size order, with stock; sizes the colour is not made in come back as "out". */
export function sizeOptions(product: Pick<ProductDetail, "sizes" | "variants">, colourId: string | null, availability: Availability | null): SizeOption[] {
  const live = new Map((availability?.variants ?? []).map((v) => [v.variantId, v]));
  return product.sizes.map((size) => {
    const variant = product.variants.find((v) => v.colourId === colourId && v.size === size);
    const stock = variant ? live.get(variant.id) : undefined;
    return {
      size,
      variantId: variant?.id ?? null,
      // Until availability arrives, sizes that exist are shown as available (the page is never blocked on it).
      stock: !variant ? "out" : availability ? (stock?.stock ?? "out") : "in_stock",
      left: stock?.left ?? null,
      priceMinor: stock?.priceMinor ?? null,
      compareAtMinor: stock?.compareAtMinor ?? null,
    };
  });
}

/** The colour named in the URL (?colour=sky-blue), else the first colour. */
export function colourFromParam(colours: DetailColour[], param: string | null, toParam: (name: string) => string): DetailColour | null {
  if (param) {
    const match = colours.find((c) => toParam(c.name) === param.toLowerCase());
    if (match) {
      return match;
    }
  }

  return colours[0] ?? null;
}

/**
 * The price to show for the current choice: the chosen size's live price, else the cheapest live price of the colour,
 * else the static price from the page data.
 */
export function displayPrice(options: SizeOption[], chosen: string | null, fallback: { priceMinor: number; compareAtMinor: number | null }): { priceMinor: number; compareAtMinor: number | null } {
  const picked = options.find((o) => o.size === chosen && o.priceMinor !== null);
  if (picked) {
    return { priceMinor: picked.priceMinor!, compareAtMinor: picked.compareAtMinor };
  }

  const priced = options.filter((o) => o.priceMinor !== null).sort((a, b) => a.priceMinor! - b.priceMinor!);
  return priced.length > 0 ? { priceMinor: priced[0].priceMinor!, compareAtMinor: priced[0].compareAtMinor } : fallback;
}

/** The note under a size chip: "2 left" when low, nothing otherwise. */
export function stockNote(option: SizeOption): string | undefined {
  return option.stock === "low" && option.left ? `${option.left} left` : undefined;
}
