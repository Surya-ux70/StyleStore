import { getProducts } from "@/lib/store/server";
import { ProductCard } from "../listing/ProductCard";
import { WishlistButton } from "../store/WishlistButton";
import { ProductCardSkeleton } from "../ui/Skeleton";
import { SectionTitle } from "./SectionTitle";

const RAIL_SIZES = "(min-width: 1024px) 22vw, (min-width: 768px) 30vw, 44vw";

/** A horizontal rail of products ("New drops", "Bestsellers") for a catalog query, with a link to the full listing. */
export async function ProductRail({ title, href, query, excludeId }: { title: string; href: string; query: string; excludeId?: string }) {
  const page = await getProducts(query);
  const items = page.items.filter((p) => p.id !== excludeId).slice(0, excludeId ? Math.max(page.items.length - 1, 0) : undefined);
  if (items.length === 0) {
    return null;
  }

  return (
    <section className="mx-auto max-w-store py-8 md:px-6" aria-label={title}>
      <div className="px-4 md:px-0">
        <SectionTitle title={title} href={href} />
      </div>
      <ul className="no-scrollbar flex snap-x snap-mandatory gap-2 overflow-x-auto scroll-px-4 px-4 md:gap-4 md:px-0">
        {items.map((card) => (
          <li key={card.id} className="w-[44vw] shrink-0 snap-start md:w-[30vw] lg:w-[calc((100%-3rem)/4)]">
            <ProductCard card={card} sizes={RAIL_SIZES} actions={<WishlistButton productId={card.id} title={card.title} />} />
          </li>
        ))}
      </ul>
    </section>
  );
}

export function ProductRailSkeleton({ title }: { title: string }) {
  return (
    <section className="mx-auto max-w-store py-8 md:px-6" aria-label={title} aria-busy="true">
      <div className="px-4 md:px-0">
        <SectionTitle title={title} />
      </div>
      <div className="flex gap-2 overflow-hidden px-4 md:gap-4 md:px-0">
        {Array.from({ length: 4 }, (_, i) => (
          <div key={i} className="w-[44vw] shrink-0 md:w-[30vw] lg:w-[calc((100%-3rem)/4)]">
            <ProductCardSkeleton />
          </div>
        ))}
      </div>
    </section>
  );
}
