"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { CategoryTree } from "./CategoryTree";
import { CollectionsTab } from "./CollectionsTab";
import { BrandsTab, ProductTypesTab, SizeChartsTab } from "./ReferenceTabs";

const TABS = [
  { id: "collections", label: "Collections", render: () => <CollectionsTab /> },
  { id: "categories", label: "Categories", render: () => <CategoryTree /> },
  { id: "brands", label: "Brands", render: () => <BrandsTab /> },
  { id: "size-charts", label: "Size charts", render: () => <SizeChartsTab /> },
  { id: "product-types", label: "Product types", render: () => <ProductTypesTab /> },
];

/** Collections and the rest of the catalog's structure, one tab each (the tab is kept in the URL). */
export function CatalogStructurePage() {
  const router = useRouter();
  const pathname = usePathname();
  const requested = useSearchParams().get("tab");
  const tab = TABS.find((t) => t.id === requested) ?? TABS[0];

  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">Collections and categories</h1>
      <div role="tablist" aria-label="Catalog structure" className="flex flex-wrap gap-1 border-b border-line">
        {TABS.map((t) => (
          <button
            key={t.id}
            type="button"
            role="tab"
            aria-selected={t.id === tab.id}
            onClick={() => router.replace(`${pathname}?tab=${t.id}`)}
            className={`-mb-px border-b-2 px-4 py-2 text-sm font-semibold ${t.id === tab.id ? "border-foreground" : "border-transparent text-muted"}`}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div role="tabpanel" aria-label={tab.label}>
        {tab.render()}
      </div>
    </div>
  );
}
