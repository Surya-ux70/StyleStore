import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { Suspense } from "react";
import { ListingHeader } from "@/components/listing/ListingHeader";
import { ListingView } from "@/components/listing/ListingView";
import { ProductGridSkeleton, Skeleton } from "@/components/ui/Skeleton";
import { apiQuery, EMPTY_FILTERS, PAGE_SIZE, type ListingScope } from "@/lib/store/filters";
import { getFacets, getListingInfo, getListingSlugsForBuild, getProducts } from "@/lib/store/server";

/** Used when the API cannot be reached at build time; Next.js needs at least one value with Cache Components. */
const PLACEHOLDER = "__placeholder__";

type SlugProps = { params: Promise<{ slug: string }> };

/** The menu's categories and collections are prerendered; any other slug is rendered on its first visit and then kept. */
export async function generateStaticParams() {
  const slugs = await getListingSlugsForBuild();
  return (slugs.length > 0 ? slugs : [PLACEHOLDER]).map((slug) => ({ slug }));
}

export async function generateMetadata({ params }: SlugProps): Promise<Metadata> {
  const { slug } = await params;
  const { info } = slug === PLACEHOLDER ? { info: null } : await getListingInfo(slug);
  if (!info) {
    return { title: "Not found" };
  }

  // Filtered views canonicalise to the unfiltered listing (LLD section 2).
  return { title: info.title, description: `Shop ${info.title.toLowerCase()} for men at StyleStore. Cash on delivery and easy returns.`, alternates: { canonical: `/collections/${info.slug}` } };
}

/** A category or collection listing (LLD page anatomy). */
export default function CollectionPage({ params }: SlugProps) {
  return (
    <div className="mx-auto max-w-store px-4 md:px-6">
      <Suspense fallback={<ListingSkeleton />}>
        <Listing params={params} />
      </Suspense>
    </div>
  );
}

async function Listing({ params }: SlugProps) {
  const { slug } = await params;
  if (slug === PLACEHOLDER) {
    notFound();
  }

  const { info, reachable } = await getListingInfo(slug);
  if (!info) {
    if (reachable) {
      notFound();
    }

    return <p className="py-16 text-center">This page could not be loaded. Please try again in a minute.</p>;
  }

  const scope: ListingScope = info.kind === "category" ? { category: info.slug } : { collection: info.slug };
  const [first, facets] = await Promise.all([
    getProducts(apiQuery(scope, { ...EMPTY_FILTERS, sort: "newest" }, { limit: PAGE_SIZE })),
    getFacets(apiQuery(scope, EMPTY_FILTERS, { forFacets: true })),
  ]);

  return (
    <>
      <ListingHeader title={info.title} breadcrumb={info.breadcrumb} subcategories={info.children} />
      <ListingView key={info.slug} scope={scope} initial={first} initialFacets={facets} pathname={`/collections/${info.slug}`} />
    </>
  );
}

function ListingSkeleton() {
  return (
    <div className="pt-4" aria-busy="true">
      <Skeleton className="mb-3 h-3 w-40" />
      <Skeleton className="mb-6 h-9 w-56" />
      <Skeleton className="mb-4 h-12 w-full" />
      <ProductGridSkeleton />
    </div>
  );
}
