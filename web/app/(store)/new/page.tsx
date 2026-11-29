import type { Metadata } from "next";
import { Suspense } from "react";
import { ListingHeader } from "@/components/listing/ListingHeader";
import { ListingView } from "@/components/listing/ListingView";
import { ProductGridSkeleton } from "@/components/ui/Skeleton";
import { apiQuery, EMPTY_FILTERS, PAGE_SIZE } from "@/lib/store/filters";
import { getFacets, getProducts } from "@/lib/store/server";

export const metadata: Metadata = {
  title: "New arrivals",
  description: "The newest shirts, T-shirts, jeans, trousers, jackets and shoes for men at StyleStore.",
  alternates: { canonical: "/new" },
};

/** New arrivals (LLD section 2): every product, newest first, with the same filters as any listing. */
export default function NewArrivalsPage() {
  return (
    <div className="mx-auto max-w-store px-4 md:px-6">
      <ListingHeader title="New arrivals" />
      <Suspense fallback={<ProductGridSkeleton />}>
        <NewArrivals />
      </Suspense>
    </div>
  );
}

async function NewArrivals() {
  const [first, facets] = await Promise.all([getProducts(apiQuery({}, { ...EMPTY_FILTERS, sort: "newest" }, { limit: PAGE_SIZE })), getFacets(apiQuery({}, EMPTY_FILTERS, { forFacets: true }))]);
  return <ListingView scope={{}} initial={first} initialFacets={facets} pathname="/new" />;
}
