import { describe, expect, it } from "vitest";
import { colourParam } from "@/lib/format";
import { colourFromParam, displayPrice, sizeOptions, stockNote } from "./variants";

const product = {
  sizes: ["S", "M", "L", "XL"],
  variants: [
    { id: "v-navy-s", colourId: "navy", size: "S" },
    { id: "v-navy-m", colourId: "navy", size: "M" },
    { id: "v-navy-l", colourId: "navy", size: "L" },
    { id: "v-white-m", colourId: "white", size: "M" },
  ],
};

const availability = {
  variants: [
    { variantId: "v-navy-s", colourId: "navy", size: "S", priceMinor: 99900, compareAtMinor: 129900, stock: "out" as const, left: null },
    { variantId: "v-navy-m", colourId: "navy", size: "M", priceMinor: 89900, compareAtMinor: 129900, stock: "low" as const, left: 2 },
    { variantId: "v-navy-l", colourId: "navy", size: "L", priceMinor: 99900, compareAtMinor: null, stock: "in_stock" as const, left: null },
    { variantId: "v-white-m", colourId: "white", size: "M", priceMinor: 99900, compareAtMinor: null, stock: "in_stock" as const, left: null },
  ],
};

describe("sizeOptions", () => {
  it("lists every size in the product's order with the colour's live stock", () => {
    const options = sizeOptions(product, "navy", availability);
    expect(options.map((o) => [o.size, o.stock, o.left])).toEqual([
      ["S", "out", null],
      ["M", "low", 2],
      ["L", "in_stock", null],
      ["XL", "out", null],
    ]);
    expect(options[3].variantId).toBeNull(); // navy is not made in XL
    expect(stockNote(options[1])).toBe("2 left");
    expect(stockNote(options[2])).toBeUndefined();
  });

  it("shows existing sizes as available until live stock arrives", () => {
    expect(sizeOptions(product, "white", null).map((o) => o.stock)).toEqual(["out", "in_stock", "out", "out"]);
  });
});

describe("displayPrice", () => {
  const fallback = { priceMinor: 79900, compareAtMinor: null };

  it("uses the chosen size, else the colour's cheapest, else the page price", () => {
    const options = sizeOptions(product, "navy", availability);
    expect(displayPrice(options, "L", fallback)).toEqual({ priceMinor: 99900, compareAtMinor: null });
    expect(displayPrice(options, null, fallback)).toEqual({ priceMinor: 89900, compareAtMinor: 129900 });
    expect(displayPrice(sizeOptions(product, "navy", null), null, fallback)).toEqual(fallback);
  });
});

describe("colourFromParam", () => {
  const colours = [
    { id: "navy", name: "Navy", swatchHex: "#000080" },
    { id: "sky", name: "Sky Blue", swatchHex: "#87ceeb" },
  ];

  it("finds the colour named in the URL and falls back to the first", () => {
    expect(colourFromParam(colours, "sky-blue", colourParam)?.id).toBe("sky");
    expect(colourFromParam(colours, "SKY-BLUE", colourParam)?.id).toBe("sky");
    expect(colourFromParam(colours, "purple", colourParam)?.id).toBe("navy");
    expect(colourFromParam(colours, null, colourParam)?.id).toBe("navy");
    expect(colourFromParam([], null, colourParam)).toBeNull();
  });
});
