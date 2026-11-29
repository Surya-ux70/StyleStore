import Link from "next/link";
import { percentOff } from "@/lib/format";
import type { ProductCard as Card } from "@/lib/store/types";
import { Badge } from "../ui/Badge";
import { Picture } from "../ui/Picture";
import { Price } from "../ui/Price";

const CARD_VARIANTS = ["card", "card2x"];

/** How wide a card shows in the grid (2 columns on phones, 3 on tablets, 4 from 1024 px; at most 1440 px wide). */
export const GRID_SIZES = "(min-width: 1440px) 352px, (min-width: 1024px) 24vw, (min-width: 768px) 32vw, 48vw";

type Props = {
  card: Card;
  /** The image sizes attribute; the grid's by default, rails pass their own. */
  sizes?: string;
  /** The first row on a listing: load the image at once (it may be the LCP element). */
  priority?: boolean;
  /** Buttons laid over the card (wishlist heart, quick add). They sit beside the link, never inside it. */
  actions?: React.ReactNode;
};

/**
 * A product tile (LLD page anatomy): 4:5 image that changes to the second photo on hover (or swipes to it on touch
 * screens), "% off" badge, title, price with the struck MRP, and colour dots.
 */
export function ProductCard({ card, sizes = GRID_SIZES, priority = false, actions }: Props) {
  const off = percentOff(card.priceMinor, card.compareAtMinor);
  const href = `/products/${card.slug}`;
  return (
    <div className="group @container relative flex flex-col">
      <Link href={href} className="flex flex-col gap-2">
        <div className="relative aspect-[4/5] overflow-hidden bg-grey-50">
          <div className="no-scrollbar flex h-full snap-x snap-mandatory overflow-x-auto [@media(hover:hover)]:overflow-hidden">
            <Picture keys={card.image?.variants} variants={CARD_VARIANTS} sizes={sizes} alt={card.image?.alt || card.title} className="w-full shrink-0 snap-start" priority={priority} />
            {card.hoverImage && (
              <Picture
                keys={card.hoverImage.variants}
                variants={CARD_VARIANTS}
                sizes={sizes}
                alt=""
                className="w-full shrink-0 snap-start transition-opacity duration-300 [@media(hover:hover)]:absolute [@media(hover:hover)]:inset-0 [@media(hover:hover)]:opacity-0 [@media(hover:hover)]:group-hover:opacity-100"
              />
            )}
          </div>
          {off && (
            <Badge tone="sale" className="absolute top-2 left-2">
              {off}% off
            </Badge>
          )}
        </div>
        <div className="flex flex-col gap-1 px-0.5">
          <h3 className="line-clamp-2 text-sm leading-5">{card.title}</h3>
          <Price priceMinor={card.priceMinor} compareAtMinor={card.compareAtMinor} size="sm" />
          {card.colours.length > 1 && <ColourDots colours={card.colours} />}
        </div>
      </Link>
      {actions}
    </div>
  );
}

function ColourDots({ colours }: { colours: Card["colours"] }) {
  const shown = colours.slice(0, 4);
  return (
    <p className="flex items-center gap-1" aria-label={`${colours.length} colours`}>
      {shown.map((c) => (
        <span key={c.name} title={c.name} className="h-3 w-3 rounded-full border border-grey-200" style={{ backgroundColor: c.swatchHex }} aria-hidden="true" />
      ))}
      {colours.length > shown.length && (
        <span className="text-xs text-grey-500" aria-hidden="true">
          +{colours.length - shown.length}
        </span>
      )}
    </p>
  );
}
