import { fallbackSrc, srcSet } from "@/lib/images";
import type { VariantKeys } from "@/lib/media";

type PictureProps = {
  keys: VariantKeys | null | undefined;
  /** The worker sizes to offer, smallest first (e.g. ["card", "card2x"]). */
  variants: string[];
  /** The img sizes attribute: how wide the image shows at each breakpoint. */
  sizes: string;
  alt: string;
  /** The box's aspect ratio class; the image fills it, so the layout never shifts. */
  ratio?: string;
  className?: string;
  imgClassName?: string;
  /** Above the fold (the LCP image): load at once with high priority. */
  priority?: boolean;
};

/**
 * A responsive photo: AVIF and WebP sources with srcset from the worker's sizes, inside a box of fixed aspect ratio.
 * Without keys (not processed yet) it shows the grey box only.
 */
export function Picture({ keys, variants, sizes, alt, ratio = "aspect-[4/5]", className = "", imgClassName = "", priority = false }: PictureProps) {
  const src = fallbackSrc(keys, variants);
  return (
    <div className={`relative overflow-hidden bg-grey-50 ${ratio} ${className}`}>
      {src && (
        <picture>
          <source type="image/avif" srcSet={srcSet(keys, "avif", variants)} sizes={sizes} />
          <source type="image/webp" srcSet={srcSet(keys, "webp", variants)} sizes={sizes} />
          {/* Sizes come from the worker (R2 in production); the Next.js image optimiser is deliberately not used. */}
          <img
            src={src}
            alt={alt}
            sizes={sizes}
            loading={priority ? "eager" : "lazy"}
            fetchPriority={priority ? "high" : "auto"}
            decoding={priority ? "sync" : "async"}
            className={`absolute inset-0 h-full w-full object-cover ${imgClassName}`}
          />
        </picture>
      )}
    </div>
  );
}
