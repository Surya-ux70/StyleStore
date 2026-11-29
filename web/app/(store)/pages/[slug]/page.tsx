import type { Metadata } from "next";
import { Suspense } from "react";
import { StaticPage } from "@/components/store/StaticPage";
import { Skeleton } from "@/components/ui/Skeleton";
import { COMPANY_LINKS, POLICY_LINKS } from "@/lib/store/site";
import { getPage } from "@/lib/store/server";

type SlugProps = { params: Promise<{ slug: string }> };

/** The footer's pages, by key: prerendered, and titled without asking the API (it may be unreachable at build time). */
const KNOWN = new Map([...COMPANY_LINKS, ...POLICY_LINKS].map((link) => [link.href.replace("/pages/", ""), link.label]));

/** The footer's about, contact and policy pages are prerendered; campaign pages are rendered on their first visit. */
export function generateStaticParams() {
  return [...KNOWN.keys()].map((slug) => ({ slug }));
}

export async function generateMetadata({ params }: SlugProps): Promise<Metadata> {
  const { slug } = await params;
  const title = KNOWN.get(slug) ?? (await getPage(slug)).page?.title;
  return title ? { title, alternates: { canonical: `/pages/${slug}` } } : { title: "Not found" };
}

/** Policies, about and campaign pages (LLD section 2: /pages/[slug], static, refreshed when the page is published). */
export default function Page({ params }: SlugProps) {
  return (
    <Suspense
      fallback={
        <div className="mx-auto max-w-3xl px-4 pt-8 md:px-6" aria-busy="true">
          <Skeleton className="mb-6 h-10 w-2/3" />
          <Skeleton className="mb-3 h-4 w-full" />
          <Skeleton className="mb-3 h-4 w-5/6" />
          <Skeleton className="h-4 w-4/6" />
        </div>
      }
    >
      <Content params={params} />
    </Suspense>
  );
}

async function Content({ params }: SlugProps) {
  const { slug } = await params;
  return <StaticPage pageKey={slug} />;
}
