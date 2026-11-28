"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useCallback, useEffect, useState } from "react";
import { api, ApiError } from "@/lib/api";
import type { AdminBrand, AdminCategory, AdminProduct, AdminProductType, AdminSizeChart } from "@/lib/admin/types";
import { StatusBadge } from "../ui/Badge";
import { ErrorState, Loading } from "../ui/States";
import { ColoursTab } from "./ColoursTab";
import { DetailsTab } from "./DetailsTab";
import { PublishTab } from "./PublishTab";
import { VariantsTab } from "./VariantsTab";

export type Reference = { types: AdminProductType[]; categories: AdminCategory[]; brands: AdminBrand[]; sizeCharts: AdminSizeChart[] };

const TABS = [
  { id: "details", label: "Details" },
  { id: "colours", label: "Colours & photos" },
  { id: "variants", label: "Sizes & prices" },
  { id: "publish", label: "Preview & publish" },
] as const;

type TabId = (typeof TABS)[number]["id"];

/**
 * The product editor (build plan 7.2): Details, Colours & photos, Sizes & prices (the colour × size matrix) and Preview &
 * publish. A new product starts on Details; the other tabs open once it has been saved.
 */
export function ProductEditor({ id }: { id?: string }) {
  const router = useRouter();
  const params = useSearchParams();
  const requested = params.get("tab");
  const [tab, setTab] = useState<TabId>(TABS.some((t) => t.id === requested) ? (requested as TabId) : "details");
  const [product, setProduct] = useState<AdminProduct | null>(null);
  const [reference, setReference] = useState<Reference | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    Promise.all([
      api<AdminProductType[]>("/api/v1/admin/product-types"),
      api<AdminCategory[]>("/api/v1/admin/categories"),
      api<AdminBrand[]>("/api/v1/admin/brands"),
      api<AdminSizeChart[]>("/api/v1/admin/size-charts"),
      id ? api<AdminProduct>(`/api/v1/admin/products/${id}`) : Promise.resolve(null),
    ])
      .then(([types, categories, brands, sizeCharts, loaded]) => {
        if (active) {
          setReference({ types, categories, brands, sizeCharts });
          setProduct(loaded);
        }
      })
      .catch((e: unknown) => active && setError(e instanceof ApiError && e.status === 404 ? "This product does not exist." : "The product could not be loaded."));
    return () => {
      active = false;
    };
  }, [id]);

  const refresh = useCallback(async () => {
    if (id) {
      setProduct(await api<AdminProduct>(`/api/v1/admin/products/${id}`));
    }
  }, [id]);

  if (error) {
    return <ErrorState message={error} />;
  }

  if (!reference || (id && !product)) {
    return <Loading />;
  }

  const type = reference.types.find((t) => t.slug === product?.productType);

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center gap-3">
        <Link href="/admin/products" className="text-sm text-muted hover:underline">
          ← Products
        </Link>
        <h1 className="text-2xl font-bold">{product?.title ?? "New product"}</h1>
        {product && <StatusBadge status={product.status} label={product.status === "active" ? "Live" : undefined} />}
      </div>

      <div role="tablist" aria-label="Product editor" className="flex flex-wrap gap-1 border-b border-line">
        {TABS.map((t) => (
          <button
            key={t.id}
            id={`tab-${t.id}`}
            type="button"
            role="tab"
            aria-selected={tab === t.id}
            aria-controls={`panel-${t.id}`}
            disabled={!product && t.id !== "details"}
            onClick={() => setTab(t.id)}
            className={`-mb-px border-b-2 px-4 py-2 text-sm font-semibold disabled:opacity-40 ${tab === t.id ? "border-foreground" : "border-transparent text-muted"}`}
          >
            {t.label}
          </button>
        ))}
      </div>

      <div id={`panel-${tab}`} role="tabpanel" aria-labelledby={`tab-${tab}`}>
        {tab === "details" && (
          <DetailsTab
            product={product}
            reference={reference}
            onSaved={(saved, created) => {
              setProduct(saved);
              if (created) {
                router.replace(`/admin/products/${saved.id}?tab=colours`);
              }
            }}
          />
        )}
        {tab === "colours" && product && <ColoursTab product={product} onChange={setProduct} onRefresh={refresh} />}
        {tab === "variants" && product && <VariantsTab product={product} type={type} onChange={setProduct} />}
        {tab === "publish" && product && <PublishTab product={product} onChange={setProduct} />}
      </div>
    </div>
  );
}
