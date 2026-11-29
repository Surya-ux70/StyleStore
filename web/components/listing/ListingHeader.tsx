import Link from "next/link";
import type { ListingLink } from "@/lib/store/types";

/** Breadcrumb, title with product count and subcategory chips, above a listing grid (LLD page anatomy). */
export function ListingHeader({ title, breadcrumb = [], subcategories = [], total }: { title: string; breadcrumb?: ListingLink[]; subcategories?: ListingLink[]; total?: number }) {
  return (
    <header className="flex flex-col gap-3 pt-4 pb-4">
      <nav aria-label="Breadcrumb">
        <ol className="flex flex-wrap items-center gap-1 text-xs text-grey-500">
          <li>
            <Link href="/" className="hover:underline">
              Home
            </Link>
          </li>
          {breadcrumb.map((crumb) => (
            <li key={crumb.href} className="flex items-center gap-1">
              <span aria-hidden="true">/</span>
              <Link href={crumb.href} className="hover:underline">
                {crumb.title}
              </Link>
            </li>
          ))}
          <li className="flex items-center gap-1" aria-current="page">
            <span aria-hidden="true">/</span>
            <span className="text-ink">{title}</span>
          </li>
        </ol>
      </nav>
      <div className="flex items-baseline gap-3">
        <h1 className="font-display text-[1.75rem] leading-tight font-bold uppercase md:text-display">{title}</h1>
        {total !== undefined && <span className="text-sm text-grey-500">{total} products</span>}
      </div>
      {subcategories.length > 0 && (
        <ul className="no-scrollbar -mx-4 flex gap-2 overflow-x-auto px-4 md:mx-0 md:flex-wrap md:px-0">
          {subcategories.map((child) => (
            <li key={child.href} className="shrink-0">
              <Link href={child.href} className="inline-flex h-9 items-center border border-grey-200 px-3 text-sm hover:border-ink">
                {child.title}
              </Link>
            </li>
          ))}
        </ul>
      )}
    </header>
  );
}
