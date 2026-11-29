import { Suspense } from "react";
import { Blocks } from "@/components/blocks/Blocks";
import { ProductRail, ProductRailSkeleton } from "@/components/blocks/ProductRail";
import { TrustBar } from "@/components/blocks/TrustBar";
import { Skeleton } from "@/components/ui/Skeleton";
import { getPage } from "@/lib/store/server";

/**
 * Home (LLD page anatomy): the blocks published in the admin's page builder, in order, then the trust bar. Static: the
 * worker revalidates it (tags home, page:home and catalog) when the page or the products change.
 */
export default function HomePage() {
  return (
    <>
      <Suspense fallback={<HomeSkeleton />}>
        <HomeBlocks />
      </Suspense>
      <TrustBar />
    </>
  );
}

async function HomeBlocks() {
  const { page } = await getPage("home");
  if (!page || page.blocks.length === 0) {
    // Nothing published yet: show the newest products rather than an empty page.
    return (
      <>
        <h1 className="sr-only">StyleStore</h1>
        <Suspense fallback={<ProductRailSkeleton title="New arrivals" />}>
          <ProductRail title="New arrivals" href="/new" query="sort=newest&limit=12" />
        </Suspense>
      </>
    );
  }

  return (
    <>
      <h1 className="sr-only">{page.title === "Home" ? "StyleStore" : page.title}</h1>
      <Blocks blocks={page.blocks} />
    </>
  );
}

function HomeSkeleton() {
  return (
    <div aria-busy="true" aria-label="Loading">
      <Skeleton className="aspect-[4/5] w-full md:aspect-[16/7]" />
      <ProductRailSkeleton title="New drops" />
    </div>
  );
}
