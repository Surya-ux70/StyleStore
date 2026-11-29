"use client";

import { useState } from "react";
import { analytics, rupees } from "@/lib/analytics";
import { colourParam } from "@/lib/format";
import { addToBag, BagNotReadyError } from "@/lib/store/bag";
import { fetchAvailability, fetchProductDetail } from "@/lib/store/client";
import type { Availability, ProductCard, ProductDetail } from "@/lib/store/types";
import { colourFromParam, displayPrice, sizeOptions } from "@/lib/store/variants";
import { NotifyMe } from "../product/NotifyMe";
import { ColourSwatches, SizeSelector } from "../product/Pickers";
import { Button } from "../ui/Button";
import { Picture } from "../ui/Picture";
import { Price } from "../ui/Price";
import { Sheet } from "../ui/Sheet";
import { Skeleton } from "../ui/Skeleton";
import { useToast } from "../ui/Toast";

type Loaded = { product: ProductDetail; availability: Availability | null };

/**
 * Quick add from a product card (LLD: thumbnail, price, size chips, Add). The product's colours and sizes and their live
 * stock are fetched when the sheet opens.
 */
export function QuickAdd({ card }: { card: ProductCard }) {
  const toast = useToast();
  const [open, setOpen] = useState(false);
  const [loaded, setLoaded] = useState<Loaded | null>(null);
  const [failed, setFailed] = useState(false);
  const [colourId, setColourId] = useState<string | null>(null);
  const [size, setSize] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = () => {
    setFailed(false);
    fetchProductDetail(card.slug)
      .then(async (product) => {
        const availability = await fetchAvailability(product.id).catch(() => null);
        setLoaded({ product, availability });
        setColourId((current) => current ?? colourFromParam(product.colours, null, colourParam)?.id ?? null);
      })
      .catch(() => setFailed(true));
  };

  const openSheet = () => {
    setOpen(true);
    if (!loaded) {
      load();
    }
  };

  const options = loaded ? sizeOptions(loaded.product, colourId, loaded.availability) : [];
  const chosen = options.find((o) => o.size === size);
  const price = displayPrice(options, size, { priceMinor: card.priceMinor, compareAtMinor: card.compareAtMinor });
  const colourPhoto = loaded?.product.media.find((m) => m.colourId === colourId) ?? null;

  const add = async () => {
    if (!chosen?.variantId) {
      return;
    }

    setBusy(true);
    try {
      await addToBag(chosen.variantId);
      analytics.addToCart({ item_id: card.id, item_name: card.title, price: rupees(price.priceMinor), item_variant: chosen.size, quantity: 1 });
      toast.show("Added to your bag.");
      setOpen(false);
    } catch (error) {
      toast.show(error instanceof BagNotReadyError ? error.message : "Could not add to the bag. Try again.", error instanceof BagNotReadyError ? "info" : "error");
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      {/* The card is a size container: its 4:5 image is 125% of its width tall, so this sits in the image's bottom corner. */}
      <button
        type="button"
        onClick={openSheet}
        aria-label={`Quick add ${card.title}`}
        aria-haspopup="dialog"
        className="absolute top-[calc(125cqw-2.75rem)] right-2 flex h-9 w-9 items-center justify-center bg-paper/90 text-xl leading-none shadow-sm hover:bg-paper"
      >
        <span aria-hidden="true">+</span>
      </button>
      <Sheet open={open} onClose={() => setOpen(false)} title="Choose your size">
        <div className="flex gap-3">
          <Picture keys={(colourPhoto?.variants ?? card.image?.variants) || null} variants={["thumb", "card"]} sizes="96px" alt="" className="w-24 shrink-0" />
          <div className="flex flex-col gap-1">
            <p className="text-sm font-medium">{card.title}</p>
            <Price priceMinor={price.priceMinor} compareAtMinor={price.compareAtMinor} size="sm" />
          </div>
        </div>
        <div className="mt-5 flex flex-col gap-5">
          {failed && (
            <div className="flex flex-col items-start gap-2 text-sm">
              <p>Sizes could not be loaded.</p>
              <Button variant="secondary" onClick={load}>
                Try again
              </Button>
            </div>
          )}
          {!loaded && !failed && (
            <div className="flex gap-2" aria-label="Loading sizes" role="status">
              {Array.from({ length: 5 }, (_, i) => (
                <Skeleton key={i} className="h-11 w-11" />
              ))}
            </div>
          )}
          {loaded && (
            <>
              {loaded.product.colours.length > 1 && (
                <ColourSwatches
                  colours={loaded.product.colours}
                  selectedId={colourId}
                  onSelect={(c) => {
                    setColourId(c.id);
                    setSize(null);
                  }}
                />
              )}
              <SizeSelector options={options} selected={size} onSelect={setSize} />
              {chosen?.stock === "out" && chosen.variantId ? (
                <NotifyMe key={chosen.variantId} variantId={chosen.variantId} size={chosen.size} />
              ) : (
                <Button block size="lg" onClick={add} disabled={!chosen?.variantId} busy={busy}>
                  {chosen ? "Add to bag" : "Choose a size"}
                </Button>
              )}
            </>
          )}
        </div>
      </Sheet>
    </>
  );
}
