/**
 * What the store reads from the public API (camelCase JSON; money in paise). Mirrors the .NET records in the Catalog,
 * Content and Shipping modules; a typed client generated from the OpenAPI document will replace these (build plan 15).
 */

import type { VariantKeys } from "@/lib/media";

export type CardImage = { key: string; alt: string; variants: VariantKeys };

export type ColourSwatch = { name: string; swatchHex: string };

export type ProductCard = {
  id: string;
  slug: string;
  title: string;
  priceMinor: number;
  compareAtMinor: number | null;
  image: CardImage | null;
  hoverImage: CardImage | null;
  colours: ColourSwatch[];
};

export type ProductPage = { items: ProductCard[]; nextCursor: string | null; total: number };

export type FacetValue = { value: string; label: string; count: number };

export type Facet = { key: "size" | "colour" | "fit"; values: FacetValue[] };

export type FacetResult = { facets: Facet[] };

export type ListingLink = { slug: string; title: string; href: string };

export type ListingInfo = {
  kind: "category" | "collection";
  slug: string;
  title: string;
  imageKey: string | null;
  breadcrumb: ListingLink[];
  children: ListingLink[];
};

export type DetailColour = { id: string; name: string; swatchHex: string };

export type DetailMedia = { id: string; colourId: string | null; kind: string; alt: string; width: number | null; height: number | null; key: string; variants: VariantKeys };

export type DetailVariant = { id: string; colourId: string; size: string };

/** {"S": {"chest_cm": 96, "length_cm": 70}, "M": {...}} */
export type SizeChart = { name: string; measurements: Record<string, Record<string, number>> };

export type ProductDetail = {
  id: string;
  slug: string;
  title: string;
  description: string;
  productType: string;
  brand: { name: string; slug: string } | null;
  attributes: Record<string, unknown>;
  modelInfo: string | null;
  seoTitle: string | null;
  seoDescription: string | null;
  publishedAt: string | null;
  priceMinor: number;
  compareAtMinor: number | null;
  categories: { slug: string; name: string }[];
  colours: DetailColour[];
  sizes: string[];
  variants: DetailVariant[];
  media: DetailMedia[];
  sizeChart: SizeChart | null;
};

export type StockState = "in_stock" | "low" | "out";

export type VariantAvailability = { variantId: string; colourId: string; size: string; priceMinor: number; compareAtMinor: number | null; stock: StockState; left: number | null };

export type Availability = { variants: VariantAvailability[] };

export type MenuItem = { type: "category" | "collection" | "link"; slug: string | null; name: string; href: string; imageKey: string | null; children: MenuItem[] };

export type OfferItem = { text: string; href: string | null };

export type Navigation = { menu: MenuItem[]; offers: OfferItem[] };

export type HeroSlide = { desktopImageKey: string; mobileImageKey: string; alt: string; headline: string | null; subheadline: string | null; ctaLabel: string | null; href: string };

export type StoreBlock =
  | { id: string; type: "hero"; data: { slides: HeroSlide[] } }
  | { id: string; type: "category_tiles"; data: { title: string | null; tiles: { id: string; slug: string; name: string; imageKey: string | null; href: string }[] } }
  | { id: string; type: "product_rail"; data: { title: string | null; limit: number; collection: { id: string; slug: string; title: string; href: string } } }
  | { id: string; type: "looks_rail"; data: { title: string; limit: number } }
  | { id: string; type: "offer_strip"; data: { text: string; href: string | null } }
  | { id: string; type: "image_grid"; data: { title: string | null; columns: number; items: { imageKey: string; alt: string; caption: string | null; href: string | null }[] } }
  | { id: string; type: "text"; data: { title: string | null; markdown: string } };

export type StorePage = { key: string; title: string; blocks: StoreBlock[] };

export type Suggestions = {
  products: { id: string; slug: string; title: string; priceMinor: number; image: CardImage | null }[];
  categories: { slug: string; name: string }[];
};

export type Serviceability = {
  pincode: string;
  serviceable: boolean;
  cod: boolean;
  etaFrom: string | null;
  etaTo: string | null;
  city: string | null;
  state: string | null;
  stateCode: string | null;
};

export type WishlistEntry = { productId: string; addedAt: string; product: ProductCard | null };

export type Wishlist = { items: WishlistEntry[] };
