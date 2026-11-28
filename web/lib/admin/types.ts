/** Shapes of the admin API (ASP.NET records, camelCase JSON). Money is integer paise. */

import type { VariantKeys } from "@/lib/media";

export type ProductStatus = "draft" | "active" | "archived";

export type AdminProductRow = {
  id: string;
  slug: string;
  title: string;
  status: ProductStatus;
  productType: string;
  priceFrom: number | null;
  variantCount: number;
  available: number;
  thumbnail: string | null;
  updatedAt: string;
};

export type AdminProductPage = { items: AdminProductRow[]; nextCursor: string | null; total: number };

export type AdminColour = { id: string; name: string; swatchHex: string; sortOrder: number };

export type AdminVariant = {
  id: string;
  colourId: string;
  size: string;
  sizeSort: number;
  sku: string;
  barcode: string | null;
  priceMinor: number;
  compareAtMinor: number | null;
  isActive: boolean;
  onHand: number;
  reserved: number;
  weightGrams: number;
};

export type MediaStatus = "uploading" | "processing" | "ready" | "failed" | "deleted";

export type AdminMedia = {
  id: string;
  colourId: string | null;
  kind: string;
  status: MediaStatus;
  alt: string;
  sortOrder: number;
  variantKeys: VariantKeys;
  width: number | null;
  height: number | null;
  failureReason: string | null;
  fileName: string | null;
};

export type MediaState = AdminMedia & { purpose: string; productId: string | null; crop: string | null; createdAt: string };

export type AdminProduct = {
  id: string;
  slug: string;
  title: string;
  description: string;
  productType: string;
  brandId: string | null;
  categoryIds: string[];
  attributes: Record<string, string>;
  modelInfo: string | null;
  sizeChartId: string | null;
  tags: string[];
  seoTitle: string | null;
  seoDescription: string | null;
  hsnCode: string;
  status: ProductStatus;
  publishedAt: string | null;
  createdAt: string;
  updatedAt: string;
  colours: AdminColour[];
  variants: AdminVariant[];
  media: AdminMedia[];
};

export type AttributeField = { key: string; label: string; type: "text" | "select"; options: string[]; required: boolean };

export type AdminProductType = {
  id: string;
  slug: string;
  name: string;
  attributeSchema: { fields: AttributeField[] };
  sizes: string[];
  requiresSizeChart: boolean;
  hsnCode: string;
  sortOrder: number;
  productCount: number;
};

export type AdminCategory = {
  id: string;
  parentId: string | null;
  slug: string;
  name: string;
  imageKey: string | null;
  sortOrder: number;
  productCount: number;
  children: AdminCategory[];
};

export type AdminBrand = { id: string; name: string; slug: string; story: string | null; productCount: number };

export type AdminSizeChart = { id: string; name: string; measurements: Record<string, Record<string, number>>; productCount: number };

export type BulkStatusResult = { id: string; ok: boolean; status: string | null; problems: string[] };

/** The category tree as an indented flat list, for selects. */
export function flattenCategories(nodes: AdminCategory[], depth = 0): { category: AdminCategory; depth: number }[] {
  return nodes.flatMap((node) => [{ category: node, depth }, ...flattenCategories(node.children, depth + 1)]);
}

/** ₹1,299 or ₹1,299.50 from paise. */
export function rupees(paise: number | null | undefined): string {
  if (paise === null || paise === undefined) {
    return "—";
  }

  const value = paise / 100;
  return `₹${value.toLocaleString("en-IN", { minimumFractionDigits: Number.isInteger(value) ? 0 : 2, maximumFractionDigits: 2 })}`;
}

/** "1299" or "1,299.50" → paise; null when it is not an amount. */
export function toPaise(text: string): number | null {
  const clean = text.replace(/[₹,\s]/g, "");
  if (!/^\d+(\.\d{1,2})?$/.test(clean)) {
    return null;
  }

  return Math.round(Number(clean) * 100);
}
