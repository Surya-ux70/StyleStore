import Link from "next/link";
import { Suspense } from "react";
import ReactMarkdown from "react-markdown";
import { siblingKeys } from "@/lib/images";
import type { StoreBlock } from "@/lib/store/types";
import { Picture } from "../ui/Picture";
import { HeroCarousel } from "./HeroCarousel";
import { ProductRail, ProductRailSkeleton } from "./ProductRail";
import { SectionTitle } from "./SectionTitle";

type Block<T extends StoreBlock["type"]> = Extract<StoreBlock, { type: T }>;

/** Renders a published page's blocks in order (home, campaigns, policies). Unknown types are skipped. */
export function Blocks({ blocks }: { blocks: StoreBlock[] }) {
  const firstHero = blocks.findIndex((b) => b.type === "hero");
  return (
    <>
      {blocks.map((block, index) => {
        switch (block.type) {
          case "hero":
            return <HeroCarousel key={block.id} slides={block.data.slides} eager={index === firstHero} />;
          case "category_tiles":
            return <CategoryTiles key={block.id} block={block} />;
          case "product_rail":
            return (
              <Suspense key={block.id} fallback={<ProductRailSkeleton title={block.data.title ?? block.data.collection.title} />}>
                <ProductRail title={block.data.title ?? block.data.collection.title} href={block.data.collection.href} query={new URLSearchParams({ collection: block.data.collection.slug, limit: String(block.data.limit) }).toString()} />
              </Suspense>
            );
          case "offer_strip":
            return <OfferBanner key={block.id} block={block} />;
          case "image_grid":
            return <ImageGrid key={block.id} block={block} />;
          case "text":
            return <TextBlock key={block.id} block={block} />;
          case "looks_rail":
            // Looks arrive in M7; until then the rail has nothing to show.
            return null;
          default:
            return null;
        }
      })}
    </>
  );
}

function CategoryTiles({ block }: { block: Block<"category_tiles"> }) {
  return (
    <section className="mx-auto max-w-store px-4 py-10 md:px-6">
      {block.data.title && <SectionTitle title={block.data.title} />}
      <ul className="grid grid-cols-2 gap-2 sm:grid-cols-3 md:gap-4 lg:grid-cols-6">
        {block.data.tiles.map((tile) => (
          <li key={tile.id}>
            <Link href={tile.href} className="group block">
              <Picture keys={siblingKeys(tile.imageKey)} variants={["card", "card2x"]} sizes="(min-width: 1024px) 16vw, (min-width: 640px) 32vw, 48vw" alt="" imgClassName="transition-transform duration-500 group-hover:scale-105" />
              <span className="mt-2 block text-center text-sm font-semibold tracking-wide uppercase">{tile.name}</span>
            </Link>
          </li>
        ))}
      </ul>
    </section>
  );
}

function OfferBanner({ block }: { block: Block<"offer_strip"> }) {
  const text = <span className="font-display text-xl font-bold tracking-wide uppercase md:text-2xl">{block.data.text}</span>;
  return (
    <section className="my-6 bg-sale px-4 py-5 text-center text-paper">
      {block.data.href ? (
        <Link href={block.data.href} className="underline-offset-4 hover:underline">
          {text}
        </Link>
      ) : (
        text
      )}
    </section>
  );
}

const gridColumns: Record<number, string> = { 2: "md:grid-cols-2", 3: "md:grid-cols-3", 4: "md:grid-cols-4" };

function ImageGrid({ block }: { block: Block<"image_grid"> }) {
  const columns = block.data.columns;
  return (
    <section className="mx-auto max-w-store px-4 py-10 md:px-6">
      {block.data.title && <SectionTitle title={block.data.title} />}
      <ul className={`grid grid-cols-2 gap-2 md:gap-4 ${gridColumns[columns] ?? "md:grid-cols-2"}`}>
        {block.data.items.map((item, i) => {
          const keys = siblingKeys(item.imageKey);
          const portrait = keys !== null && "card" in keys;
          const body = (
            <>
              <Picture keys={keys} variants={portrait ? ["card", "card2x", "detail"] : ["small", "medium", "large"]} sizes={`(min-width: 768px) ${Math.round(100 / columns)}vw, 50vw`} alt={item.alt} ratio={portrait ? "aspect-[4/5]" : "aspect-video"} />
              {item.caption && <span className="mt-2 block text-sm font-semibold tracking-wide uppercase">{item.caption}</span>}
            </>
          );
          return (
            <li key={i}>
              {item.href ? (
                <Link href={item.href} className="block">
                  {body}
                </Link>
              ) : (
                body
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}

/** Markdown from the admin. Raw HTML in it is not rendered, and unsafe link protocols are dropped by react-markdown. */
export function TextBlock({ block }: { block: Block<"text"> }) {
  return (
    <section className="mx-auto max-w-3xl px-4 py-8 md:px-6">
      {block.data.title && <h2 className="mb-4 font-display text-2xl font-bold uppercase">{block.data.title}</h2>}
      <div className="text-[15px] leading-7 text-neutral-800 [&_a]:underline [&_a]:underline-offset-2 [&_h2]:mt-8 [&_h2]:mb-3 [&_h2]:font-display [&_h2]:text-2xl [&_h2]:font-bold [&_h2]:uppercase [&_h3]:mt-6 [&_h3]:mb-2 [&_h3]:font-semibold [&_li]:ml-5 [&_li]:list-disc [&_ol>li]:list-decimal [&_p]:mb-4 [&_strong]:font-semibold [&_ul]:mb-4">
        <ReactMarkdown>{block.data.markdown}</ReactMarkdown>
      </div>
    </section>
  );
}
