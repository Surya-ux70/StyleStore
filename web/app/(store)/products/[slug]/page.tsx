import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { Suspense } from "react";
import { ProductRail, ProductRailSkeleton } from "@/components/blocks/ProductRail";
import { ProductClient } from "@/components/product/ProductClient";
import { ProductDetails } from "@/components/product/ProductDetails";
import { Skeleton } from "@/components/ui/Skeleton";
import { plainText } from "@/lib/format";
import { fallbackSrc } from "@/lib/images";
import { getNavigation, getProduct, getProductSlugsForBuild } from "@/lib/store/server";
import type { ProductDetail } from "@/lib/store/types";

const PLACEHOLDER = "__placeholder__";

type SlugProps = { params: Promise<{ slug: string }> };

/** The newest products are prerendered; the rest are rendered on their first visit and then kept until they change. */
export async function generateStaticParams() {
  const slugs = await getProductSlugsForBuild();
  return (slugs.length > 0 ? slugs : [PLACEHOLDER]).map((slug) => ({ slug }));
}

export async function generateMetadata({ params }: SlugProps): Promise<Metadata> {
  const { slug } = await params;
  const { product } = slug === PLACEHOLDER ? { product: null } : await getProduct(slug);
  if (!product) {
    return { title: "Not found" };
  }

  const image = product.media[0] ? fallbackSrc(product.media[0].variants, ["card2x", "detail"]) : null;
  const description = product.seoDescription ?? plainText(product.description);
  return {
    title: product.seoTitle ?? product.title,
    description,
    // One canonical per product: colour is a parameter (LLD section 2).
    alternates: { canonical: `/products/${product.slug}` },
    openGraph: { title: product.title, description, type: "website", images: image ? [{ url: image, alt: product.media[0].alt || product.title }] : undefined },
  };
}

/** The product page (LLD page anatomy). Static and cached; live price and stock are fetched in the browser. */
export default function ProductPage({ params }: SlugProps) {
  return (
    <div className="mx-auto max-w-store pb-28 md:px-6 lg:pt-6 lg:pb-0">
      <Suspense fallback={<ProductSkeleton />}>
        <Product params={params} />
      </Suspense>
    </div>
  );
}

async function Product({ params }: SlugProps) {
  const { slug } = await params;
  if (slug === PLACEHOLDER) {
    notFound();
  }

  const [{ product, reachable }, navigation] = await Promise.all([getProduct(slug), getNavigation()]);
  if (!product) {
    if (reachable) {
      notFound();
    }

    return <p className="px-4 py-16 text-center">This product could not be loaded. Please try again in a minute.</p>;
  }

  const category = product.categories[0];
  return (
    <>
      <ProductClient product={product} breadcrumb={<Breadcrumb product={product} />}>
        <ProductDetails product={product} offers={navigation.offers} />
      </ProductClient>
      {category && (
        <Suspense fallback={<ProductRailSkeleton title="You may also like" />}>
          <ProductRail title="You may also like" href={`/collections/${category.slug}`} query={`category=${encodeURIComponent(category.slug)}&limit=9`} excludeId={product.id} />
        </Suspense>
      )}
    </>
  );
}

function Breadcrumb({ product }: { product: ProductDetail }) {
  const category = product.categories[0];
  return (
    <nav aria-label="Breadcrumb">
      <ol className="flex flex-wrap items-center gap-1 text-xs text-grey-500">
        <li>
          <Link href="/" className="hover:underline">
            Home
          </Link>
        </li>
        {category && (
          <li className="flex items-center gap-1">
            <span aria-hidden="true">/</span>
            <Link href={`/collections/${category.slug}`} className="hover:underline">
              {category.name}
            </Link>
          </li>
        )}
      </ol>
    </nav>
  );
}

function ProductSkeleton() {
  return (
    <div className="lg:grid lg:grid-cols-[minmax(0,1.35fr)_minmax(0,1fr)] lg:gap-10" aria-busy="true">
      <Skeleton className="aspect-[4/5] w-full" />
      <div className="flex flex-col gap-4 px-4 pt-4 lg:px-0">
        <Skeleton className="h-3 w-24" />
        <Skeleton className="h-7 w-3/4" />
        <Skeleton className="h-6 w-32" />
        <Skeleton className="h-11 w-full" />
        <Skeleton className="h-12 w-full" />
      </div>
    </div>
  );
}
