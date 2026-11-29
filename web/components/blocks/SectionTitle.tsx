import Link from "next/link";

/** A section heading in the display face, with an optional "View all" link on the right. */
export function SectionTitle({ title, href, linkLabel = "View all" }: { title: string; href?: string; linkLabel?: string }) {
  return (
    <div className="mb-4 flex items-end justify-between gap-4">
      <h2 className="font-display text-2xl font-bold tracking-tight uppercase md:text-[1.75rem]">{title}</h2>
      {href && (
        <Link href={href} className="shrink-0 text-sm font-semibold underline underline-offset-4">
          {linkLabel}
        </Link>
      )}
    </div>
  );
}
