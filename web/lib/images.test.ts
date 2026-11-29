import { describe, expect, it } from "vitest";
import { fallbackSrc, siblingKeys, srcSet } from "./images";

const keys = {
  card: { avif: "p/a/b/h-card.avif", webp: "p/a/b/h-card.webp" },
  card2x: { avif: "p/a/b/h-card2x.avif", webp: "p/a/b/h-card2x.webp" },
  thumb: { webp: "p/a/b/h-thumb.webp" },
};

describe("srcSet", () => {
  it("lists the requested sizes that exist with their widths", () => {
    expect(srcSet(keys, "avif", ["card", "card2x", "detail"])).toBe("/media/p/a/b/h-card.avif 480w, /media/p/a/b/h-card2x.avif 960w");
    expect(srcSet(keys, "webp", ["card"])).toBe("/media/p/a/b/h-card.webp 480w");
  });

  it("falls back to WebP when a size has no AVIF, and is empty without keys", () => {
    expect(srcSet(keys, "avif", ["thumb"])).toBe("/media/p/a/b/h-thumb.webp 200w");
    expect(srcSet(null, "avif", ["card"])).toBe("");
  });
});

describe("fallbackSrc", () => {
  it("prefers the first requested size, then anything", () => {
    expect(fallbackSrc(keys, ["card2x"])).toBe("/media/p/a/b/h-card2x.webp");
    expect(fallbackSrc(keys, ["zoom"])).toBe("/media/p/a/b/h-card.webp");
    expect(fallbackSrc(undefined, ["card"])).toBeNull();
  });
});

describe("siblingKeys", () => {
  it("rebuilds every size of a wide banner from its stored key", () => {
    const wide = siblingKeys("banner/9f2c-large.webp")!;
    expect(Object.keys(wide)).toEqual(["thumb", "small", "medium", "large"]);
    expect(wide.medium).toEqual({ avif: "banner/9f2c-medium.avif", webp: "banner/9f2c-medium.webp" });
  });

  it("knows a portrait (mobile) crop by its size name", () => {
    const portrait = siblingKeys("banner/77aa-card2x.avif")!;
    expect(Object.keys(portrait)).toEqual(["thumb", "card", "card2x", "detail", "zoom"]);
  });

  it("is null for keys that do not follow the worker's naming", () => {
    expect(siblingKeys("uploads/photo.jpg")).toBeNull();
    expect(siblingKeys(null)).toBeNull();
  });
});
