import { notFound } from "next/navigation";
import { getPage } from "@/lib/store/server";
import { Blocks } from "../blocks/Blocks";

/** Keys that are not pages of their own: home lives at "/", navigation is the menu's storage. */
const RESERVED = new Set(["home", "navigation"]);

/**
 * A page-builder page at /pages/{key}: about, contact and the policies (text blocks), or a campaign. Only published pages
 * show; a draft or unknown key is a 404.
 */
export async function StaticPage({ pageKey }: { pageKey: string }) {
  if (RESERVED.has(pageKey)) {
    notFound();
  }

  const { page, reachable } = await getPage(pageKey);
  if (!page) {
    if (reachable) {
      notFound();
    }

    return <p className="px-4 py-16 text-center">This page could not be loaded. Please try again in a minute.</p>;
  }

  // Policy pages often start with a text block whose Markdown repeats the title as "## About us"; the page title stays the h1.
  return (
    <article className="pb-8">
      <h1 className="mx-auto max-w-3xl px-4 pt-8 font-display text-[1.75rem] leading-tight font-bold uppercase md:px-6 md:text-display">{page.title}</h1>
      <Blocks blocks={page.blocks} />
    </article>
  );
}
