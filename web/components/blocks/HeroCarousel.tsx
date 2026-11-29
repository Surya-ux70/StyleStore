"use client";

import Link from "next/link";
import { useRef, useState } from "react";
import { fallbackSrc, siblingKeys, srcSet } from "@/lib/images";
import type { HeroSlide } from "@/lib/store/types";
import { buttonClasses } from "../ui/Button";

const DESKTOP = ["small", "medium", "large"];
const MOBILE = ["card", "card2x", "detail"];

/**
 * The hero (LLD page anatomy): full-bleed slides, 4:5 on phones and 16:7 from 768 px, each with its own phone and desktop
 * photo. Swipe or use the dots; it does not move by itself. The first photo loads at once (it is usually the LCP image).
 */
export function HeroCarousel({ slides, eager = true }: { slides: HeroSlide[]; eager?: boolean }) {
  const track = useRef<HTMLDivElement>(null);
  const [active, setActive] = useState(0);

  const go = (index: number) => {
    const el = track.current;
    if (el) {
      el.scrollTo({ left: index * el.clientWidth, behavior: "smooth" });
    }
  };

  return (
    <section aria-roledescription="carousel" aria-label="Featured" className="relative">
      <div
        ref={track}
        className="no-scrollbar flex snap-x snap-mandatory overflow-x-auto"
        onScroll={(e) => {
          const el = e.currentTarget;
          setActive(Math.round(el.scrollLeft / Math.max(el.clientWidth, 1)));
        }}
      >
        {slides.map((slide, i) => (
          <div key={i} role="group" aria-roledescription="slide" aria-label={`${i + 1} of ${slides.length}`} className="relative w-full shrink-0 snap-start">
            <Link href={slide.href} className="block">
              <HeroPicture slide={slide} priority={eager && i === 0} />
              {(slide.headline || slide.subheadline || slide.ctaLabel) && (
                <div className="absolute inset-x-0 bottom-0 flex flex-col items-start gap-3 bg-gradient-to-t from-black/60 to-transparent px-4 pt-16 pb-10 text-paper md:px-12 md:pb-14">
                  {slide.headline && <h2 className="max-w-3xl font-display text-[2rem] leading-none font-bold uppercase md:text-display">{slide.headline}</h2>}
                  {slide.subheadline && <p className="max-w-xl text-sm md:text-base">{slide.subheadline}</p>}
                  {slide.ctaLabel && <span className={buttonClasses("secondary", "md", false, "border-paper")}>{slide.ctaLabel}</span>}
                </div>
              )}
            </Link>
          </div>
        ))}
      </div>
      {slides.length > 1 && (
        <div className="absolute inset-x-0 bottom-3 flex justify-center gap-1">
          {slides.map((_, i) => (
            <button key={i} type="button" onClick={() => go(i)} aria-label={`Show slide ${i + 1}`} aria-current={i === active ? "true" : undefined} className="flex h-6 w-6 items-center justify-center">
              <span className={`block h-1.5 rounded-full transition-all ${i === active ? "w-5 bg-paper" : "w-1.5 bg-paper/60"}`} />
            </button>
          ))}
        </div>
      )}
    </section>
  );
}

/** Art direction: the phone crop below 768 px, the wide crop above, each as AVIF with a WebP fallback. */
function HeroPicture({ slide, priority }: { slide: HeroSlide; priority: boolean }) {
  const desktop = siblingKeys(slide.desktopImageKey);
  const mobile = siblingKeys(slide.mobileImageKey);
  const src = fallbackSrc(mobile, MOBILE) ?? fallbackSrc(desktop, DESKTOP);
  return (
    <div className="relative aspect-[4/5] overflow-hidden bg-grey-50 md:aspect-[16/7]">
      {src && (
        <picture>
          {desktop && <source media="(min-width: 768px)" type="image/avif" srcSet={srcSet(desktop, "avif", DESKTOP)} sizes="100vw" />}
          {desktop && <source media="(min-width: 768px)" type="image/webp" srcSet={srcSet(desktop, "webp", DESKTOP)} sizes="100vw" />}
          {mobile && <source type="image/avif" srcSet={srcSet(mobile, "avif", MOBILE)} sizes="100vw" />}
          {mobile && <source type="image/webp" srcSet={srcSet(mobile, "webp", MOBILE)} sizes="100vw" />}
          <img
            src={src}
            alt={slide.alt}
            loading={priority ? "eager" : "lazy"}
            fetchPriority={priority ? "high" : "auto"}
            decoding={priority ? "sync" : "async"}
            className="absolute inset-0 h-full w-full object-cover"
          />
        </picture>
      )}
    </div>
  );
}
