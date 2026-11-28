import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { flattenCategories, rupees, toPaise, type AdminCategory } from "./types";
import { colourKey, parseBulkName, runLimited, uploadPhotos, type UploadProgress } from "./upload";

describe("money and categories", () => {
  it("formats paise as rupees and reads rupees back", () => {
    expect(rupees(129900)).toBe("₹1,299");
    expect(rupees(134950)).toBe("₹1,349.50");
    expect(rupees(null)).toBe("—");
    expect(toPaise("1,299.5")).toBe(129950);
    expect(toPaise("₹999")).toBe(99900);
    expect(toPaise("12.345")).toBeNull();
    expect(toPaise("free")).toBeNull();
  });

  it("flattens the category tree with depths", () => {
    const leaf: AdminCategory = { id: "b", parentId: "a", slug: "linen", name: "Linen", imageKey: null, sortOrder: 0, productCount: 0, children: [] };
    const root: AdminCategory = { ...leaf, id: "a", parentId: null, slug: "shirts", name: "Shirts", children: [leaf] };
    expect(flattenCategories([root]).map((c) => [c.category.name, c.depth])).toEqual([
      ["Shirts", 0],
      ["Linen", 1],
    ]);
  });
});

describe("bulk photo names", () => {
  it("reads product slug, colour and position", () => {
    expect(parseBulkName("oxford-shirt_navy_1.jpg")).toEqual({ slug: "oxford-shirt", colour: "navy", position: 1 });
    expect(parseBulkName("Oxford-Shirt_Sky-Blue_12.JPEG")).toEqual({ slug: "oxford-shirt", colour: "sky-blue", position: 12 });
    expect(parseBulkName("linen_off white_2.webp")).toEqual({ slug: "linen", colour: "off-white", position: 2 });
    expect(parseBulkName("IMG_2024.jpg")).toBeNull();
    expect(parseBulkName("oxford_navy_1.gif")).toBeNull();
  });

  it("compares colour names the same way", () => {
    expect(colourKey("Sky Blue")).toBe("sky-blue");
    expect(colourKey(" Off-White ")).toBe("off-white");
  });
});

describe("runLimited", () => {
  it("never runs more than the limit at once and keeps results in order", async () => {
    let running = 0;
    let peak = 0;
    const task = (value: number) => async () => {
      running++;
      peak = Math.max(peak, running);
      await new Promise((r) => setTimeout(r, 5));
      running--;
      if (value === 2) {
        throw new Error("two");
      }

      return value;
    };

    const results = await runLimited([1, 2, 3, 4, 5, 6, 7].map(task), 3);
    expect(peak).toBe(3);
    expect(results.map((r) => (r.status === "fulfilled" ? r.value : "x"))).toEqual([1, "x", 3, 4, 5, 6, 7]);
  });
});

describe("uploadPhotos", () => {
  const fetchMock = vi.fn();
  const sent: { url: string; headers: Record<string, string> }[] = [];

  class FakeXhr {
    status = 200;
    url = "";
    headers: Record<string, string> = {};
    upload: { onprogress: ((e: { lengthComputable: boolean; loaded: number; total: number }) => void) | null } = { onprogress: null };
    onload: (() => void) | null = null;
    onerror: (() => void) | null = null;
    open(_method: string, url: string) {
      this.url = url;
    }
    setRequestHeader(name: string, value: string) {
      this.headers[name] = value;
    }
    send() {
      sent.push({ url: this.url, headers: this.headers });
      setTimeout(() => {
        this.upload.onprogress?.({ lengthComputable: true, loaded: 50, total: 100 });
        if (this.url.includes("broken")) {
          this.status = 500;
        }

        this.onload?.();
      }, 1);
    }
  }

  beforeEach(() => {
    resetCsrfToken();
    sent.length = 0;
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    vi.stubGlobal("XMLHttpRequest", FakeXhr);
  });

  afterEach(() => vi.unstubAllGlobals());

  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

  it("presigns, puts each file with its headers, completes the ones that arrived and reports progress", async () => {
    const files = [new File(["a"], "a.jpg", { type: "image/jpeg" }), new File(["b"], "b.png", { type: "image/png" })];
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      // The shapes the API really sends (AdminMediaEndpoints): {items: [...]} for both presign and complete.
      .mockResolvedValueOnce(
        json({
          items: [
            { mediaId: "m1", uploadUrl: "/api/v1/dev-storage/t1", headers: { "Content-Type": "image/jpeg" }, expiresAt: "" },
            { mediaId: "m2", uploadUrl: "/api/v1/dev-storage/broken", headers: { "Content-Type": "image/png" }, expiresAt: "" },
          ],
        }),
      )
      .mockResolvedValueOnce(json({ items: [{ id: "m1", status: "processing" }] }));
    const updates: UploadProgress[][] = [];

    const ids = await uploadPhotos(files, { purpose: "product", productId: "p1", colourId: "c1", kind: "packshot" }, (p) => updates.push(p));

    expect(ids).toEqual(["m1"]);
    const presign = JSON.parse(fetchMock.mock.calls[1][1].body);
    expect(presign).toEqual({ purpose: "product", productId: "p1", colourId: "c1", kind: "packshot", files: [{ fileName: "a.jpg", contentType: "image/jpeg", sizeBytes: 1 }, { fileName: "b.png", contentType: "image/png", sizeBytes: 1 }] });
    expect(sent).toEqual([
      { url: "/api/v1/dev-storage/t1", headers: { "Content-Type": "image/jpeg" } },
      { url: "/api/v1/dev-storage/broken", headers: { "Content-Type": "image/png" } },
    ]);
    expect(fetchMock.mock.calls[2][0]).toBe("/api/v1/admin/media/complete");
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toEqual({ mediaIds: ["m1"] });
    const last = updates.at(-1)!;
    expect(last[0]).toMatchObject({ percent: 100, done: true, mediaId: "m1" });
    expect(last[1].error).toMatch(/Upload failed/);
    expect(updates.some((u) => u[0].percent === 50)).toBe(true);
  });

  it("shows the API's reason when it refuses to presign", async () => {
    fetchMock.mockResolvedValueOnce(json({ token: "csrf" })).mockResolvedValueOnce(json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { colourId: ["Choose one of the product's colours."] } }, 400));
    const updates: UploadProgress[][] = [];
    const ids = await uploadPhotos([new File(["a"], "a.jpg", { type: "image/jpeg" })], { purpose: "product", productId: "p1" }, (p) => updates.push(p));
    expect(ids).toEqual([]);
    expect(updates.at(-1)![0].error).toBe("Choose one of the product's colours.");
  });
});
