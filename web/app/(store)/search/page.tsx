import type { Metadata } from "next";
import { Suspense } from "react";
import { SearchResults } from "@/components/listing/SearchResults";
import { ProductGridSkeleton } from "@/components/ui/Skeleton";
import { getNavigation } from "@/lib/store/server";

// LLD section 2: search results are rendered in the browser and kept out of search engines.
export const metadata: Metadata = { title: "Search", robots: { index: false, follow: true } };

export default function SearchPage() {
  return (
    <div className="mx-auto max-w-store px-4 md:px-6">
      <Suspense fallback={<ProductGridSkeleton />}>
        <Search />
      </Suspense>
    </div>
  );
}

async function Search() {
  const { menu } = await getNavigation();
  return <SearchResults popular={menu.filter((m) => m.type === "category").slice(0, 8)} />;
}
