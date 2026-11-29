"use client";

import { useEffect, useRef, useState } from "react";
import { analytics, rupees } from "@/lib/analytics";
import { colourParam } from "@/lib/format";
import { addToBag, BagNotReadyError } from "@/lib/store/bag";
import { fetchAvailability } from "@/lib/store/client";
import { replaceUrl, useLocationSearch } from "@/lib/store/location";
import type { Availability, ProductDetail } from "@/lib/store/types";
import { colourFromParam, displayPrice, sizeOptions } from "@/lib/store/variants";
import { Button } from "../ui/Button";
import { Price } from "../ui/Price";
import { useToast } from "../ui/Toast";
import { WishlistButton } from "../store/WishlistButton";
import { Gallery, photosFor } from "./Gallery";
import { NotifyMe } from "./NotifyMe";
import { PincodeCheck } from "./PincodeCheck";
import { ColourSwatches, SizeSelector } from "./Pickers";
import { SizeGuide } from "./SizeGuide";

type Props = {
  product: ProductDetail;
  /** Breadcrumb above the title (server-rendered). */
  breadcrumb?: React.ReactNode;
  /** Offers and details under the buy box (server-rendered). */
  children?: React.ReactNode;
};

/**
 * The interactive part of the product page (LLD page anatomy): gallery of the chosen colour, colour swatches that switch
 * the gallery and the URL (?colour=navy), size chips with live stock, size guide, Add to bag / Buy now (sticky on
 * phones) and the pincode check. The page itself stays static: price and stock come from /availability after load.
 */
export function ProductClient({ product, breadcrumb, children }: Props) {
  const toast = useToast();
  const search = useLocationSearch();
  const colour = colourFromParam(product.colours, new URLSearchParams(search).get("colour"), colourParam);
  const [size, setSize] = useState<string | null>(null);
  const [availability, setAvailability] = useState<Availability | null>(null);
  const [sizeError, setSizeError] = useState(false);
  const [guideOpen, setGuideOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const sizeRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    analytics.viewItem({ item_id: product.id, item_name: product.title, price: rupees(product.priceMinor) });
  }, [product.id, product.title, product.priceMinor]);

  useEffect(() => {
    const controller = new AbortController();
    fetchAvailability(product.id, controller.signal)
      .then(setAvailability)
      .catch(() => undefined); // the page still works with the static price; sizes show as available until checked
    return () => controller.abort();
  }, [product.id]);

  const options = sizeOptions(product, colour?.id ?? null, availability);
  const chosen = options.find((o) => o.size === size) ?? null;
  const price = displayPrice(options, size, product);
  const lowNote = chosen?.stock === "low" && chosen.left ? `Hurry, only ${chosen.left} left in ${chosen.size}.` : null;
  const oneSize = product.sizes.length === 1;
  const selected = chosen ?? (oneSize ? options[0] : null);

  const pickColour = (id: string) => {
    const next = product.colours.find((c) => c.id === id);
    if (next) {
      setSize(null);
      replaceUrl(`/products/${product.slug}?colour=${colourParam(next.name)}`);
    }
  };

  const add = async (buyNow: boolean) => {
    if (!selected?.variantId) {
      setSizeError(true);
      sizeRef.current?.scrollIntoView({ behavior: "smooth", block: "center" });
      sizeRef.current?.querySelector("button")?.focus({ preventScroll: true });
      return;
    }

    setBusy(true);
    try {
      await addToBag(selected.variantId);
      analytics.addToCart({ item_id: product.id, item_name: product.title, price: rupees(price.priceMinor), item_variant: `${colour?.name ?? ""} / ${selected.size}`, quantity: 1 });
      toast.show(buyNow ? "Taking you to checkout…" : "Added to your bag.");
    } catch (error) {
      toast.show(error instanceof BagNotReadyError ? error.message : "Could not add to the bag. Try again.", error instanceof BagNotReadyError ? "info" : "error");
    } finally {
      setBusy(false);
    }
  };

  const soldOutChoice = selected?.stock === "out" && selected.variantId ? <NotifyMe key={selected.variantId} variantId={selected.variantId} size={selected.size} /> : null;
  const buttons = (
    <div className="flex gap-2">
      <Button size="lg" className="flex-1" onClick={() => add(false)} busy={busy}>
        Add to bag
      </Button>
      <Button size="lg" variant="secondary" className="flex-1" onClick={() => add(true)} disabled={busy}>
        Buy now
      </Button>
    </div>
  );

  return (
    <div className="lg:grid lg:grid-cols-[minmax(0,1.35fr)_minmax(0,1fr)] lg:gap-10">
      <Gallery media={photosFor(product.media, colour?.id ?? null)} title={product.title} />

      <div className="flex flex-col gap-5 px-4 pt-4 lg:sticky lg:top-20 lg:self-start lg:px-0">
        {breadcrumb}
        <div className="flex items-start justify-between gap-3">
          <div className="flex flex-col gap-1">
            {product.brand && <p className="text-xs font-semibold tracking-widest text-grey-500 uppercase">{product.brand.name}</p>}
            <h1 className="text-xl leading-snug font-medium md:text-2xl">{product.title}</h1>
          </div>
          <WishlistButton productId={product.id} title={product.title} variant="page" />
        </div>
        <div>
          <Price priceMinor={price.priceMinor} compareAtMinor={price.compareAtMinor} size="lg" />
          <p className="text-xs text-grey-500">Inclusive of all taxes</p>
        </div>

        {product.colours.length > 1 && <ColourSwatches colours={product.colours} selectedId={colour?.id ?? null} onSelect={(c) => pickColour(c.id)} />}

        {!oneSize && (
          <div ref={sizeRef}>
            <SizeSelector
              options={options}
              selected={size}
              onSelect={(s) => {
                setSize(s);
                setSizeError(false);
              }}
              action={
                product.sizeChart && (
                  <button type="button" onClick={() => setGuideOpen(true)} className="text-sm underline underline-offset-4" aria-haspopup="dialog">
                    Size guide
                  </button>
                )
              }
            />
            {sizeError && (
              <p className="mt-2 text-sm text-sale" role="alert">
                Choose a size first.
              </p>
            )}
            {lowNote && <p className="mt-2 text-sm font-medium text-sale">{lowNote}</p>}
          </div>
        )}

        {/* Desktop: the buttons sit here. Phones: a bar fixed above the tab bar. */}
        <div className="hidden lg:block">{soldOutChoice ?? buttons}</div>
        <div className="fixed inset-x-0 bottom-14 z-30 border-t border-grey-200 bg-paper px-4 py-3 pb-[calc(0.75rem+env(safe-area-inset-bottom))] lg:hidden">{soldOutChoice ?? buttons}</div>

        <PincodeCheck />
        {children}
      </div>

      {product.sizeChart && <SizeGuide open={guideOpen} onClose={() => setGuideOpen(false)} chart={product.sizeChart} sizes={product.sizes} modelInfo={product.modelInfo} />}
    </div>
  );
}
