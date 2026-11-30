"use client";

import Link from "next/link";
import { useId, useState, type FormEvent } from "react";
import { formatRupees } from "@/lib/format";
import { freeShippingProgress, MAX_QUANTITY, problemText, type Cart, type CartLine } from "@/lib/store/cart";
import { useCustomer } from "../store/CustomerProvider";
import { useWishlist } from "../store/WishlistProvider";
import { Button } from "../ui/Button";
import { Picture } from "../ui/Picture";
import { Price } from "../ui/Price";
import { useBag } from "./BagProvider";

/** The free-delivery bar: "Add ₹400 more for free delivery" or "You've unlocked free delivery". */
export function FreeShippingBar({ cart }: { cart: Cart }) {
  const progress = freeShippingProgress(cart);
  if (!progress || !cart.freeShipping) return null;
  return (
    <div className="flex flex-col gap-1.5">
      <p className="text-sm">
        {progress.done ? <strong className="text-success">You&apos;ve unlocked free delivery</strong> : <>Add <strong>{formatRupees(cart.freeShipping.remainingMinor)}</strong> more for free delivery</>}
      </p>
      <div className="h-1.5 w-full bg-grey-200" role="progressbar" aria-label="Progress to free delivery" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(progress.ratio * 100)}>
        <div className={`h-full ${progress.done ? "bg-success" : "bg-ink"}`} style={{ width: `${progress.ratio * 100}%` }} />
      </div>
    </div>
  );
}

function Stepper({ line }: { line: CartLine }) {
  const { setQuantity } = useBag();
  const max = Math.min(MAX_QUANTITY, Math.max(line.maxQuantity, line.quantity));
  const button = "flex h-9 w-9 items-center justify-center text-lg disabled:text-grey-200";
  return (
    <div className="flex items-center border border-grey-200" role="group" aria-label={`Quantity of ${line.title}`}>
      <button type="button" className={button} disabled={line.quantity <= 1} onClick={() => setQuantity(line.lineId, line.quantity - 1)} aria-label="One fewer">
        −
      </button>
      <span className="w-8 text-center text-sm tabular-nums" aria-live="polite">
        {line.quantity}
      </span>
      <button type="button" className={button} disabled={line.quantity >= max || line.problem !== null} onClick={() => setQuantity(line.lineId, line.quantity + 1)} aria-label="One more">
        +
      </button>
    </div>
  );
}

function Line({ line, compact }: { line: CartLine; compact: boolean }) {
  const { changeSize, remove } = useBag();
  const { customer } = useCustomer();
  const wishlist = useWishlist();
  const sizeId = useId();
  const problem = problemText(line);

  return (
    <li className="flex gap-3 border-b border-grey-200 py-4 last:border-b-0">
      <Link href={`/products/${line.slug}`} className="w-20 shrink-0 md:w-24" tabIndex={-1} aria-hidden="true">
        <Picture keys={line.image?.variants ?? null} variants={["thumb", "card"]} sizes="96px" alt="" />
      </Link>
      <div className="flex min-w-0 flex-1 flex-col gap-2">
        <div className="flex items-start justify-between gap-2">
          <div className="min-w-0">
            <Link href={`/products/${line.slug}`} className="line-clamp-2 text-sm font-medium hover:underline">
              {line.title}
            </Link>
            <p className="text-xs text-grey-500">{line.colour}</p>
          </div>
          <Price priceMinor={line.unitPriceMinor * line.quantity} compareAtMinor={line.compareAtMinor ? line.compareAtMinor * line.quantity : null} size="sm" className="shrink-0 justify-end" />
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {line.sizes.length > 1 ? (
            <>
              <label htmlFor={sizeId} className="sr-only">
                Size of {line.title}
              </label>
              <select id={sizeId} value={line.variantId} onChange={(e) => changeSize(line.lineId, e.target.value)} className="h-9 border border-grey-200 bg-paper px-2 text-sm">
                {line.sizes.map((s) => (
                  <option key={s.variantId} value={s.variantId} disabled={s.stock === "out" && s.variantId !== line.variantId}>
                    Size {s.size}
                    {s.stock === "out" ? " (sold out)" : ""}
                  </option>
                ))}
              </select>
            </>
          ) : (
            <span className="text-sm">Size {line.size}</span>
          )}
          <Stepper line={line} />
        </div>
        {problem && (
          <p className="text-sm text-sale" role="status">
            {problem}
          </p>
        )}
        {!problem && line.stock === "low" && line.left && <p className="text-xs text-sale">Only {line.left} left</p>}
        <div className={`flex gap-4 text-xs ${compact ? "" : "md:text-sm"}`}>
          <button type="button" className="underline" onClick={() => remove(line.lineId)} aria-label={`Remove ${line.title} from your bag`}>
            Remove
          </button>
          {customer && (
            <button
              type="button"
              className="underline"
              onClick={async () => {
                if (!wishlist.has(line.productId)) wishlist.toggle(line.productId);
                await remove(line.lineId);
              }}
              aria-label={`Move ${line.title} to your wishlist`}
            >
              Move to wishlist
            </button>
          )}
        </div>
      </div>
    </li>
  );
}

function CouponField({ cart }: { cart: Cart }) {
  const { applyCode, removeCode } = useBag();
  const [code, setCode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const id = useId();

  if (cart.coupon) {
    return (
      <div className="flex items-start justify-between gap-3 border border-dashed border-grey-500 p-3 text-sm">
        <div>
          <p className="font-semibold">{cart.coupon.code}</p>
          <p className="text-grey-500">{cart.coupon.description}</p>
          {cart.coupon.error && <p className="mt-1 text-sale">{cart.coupon.error}</p>}
        </div>
        <button type="button" className="underline" onClick={removeCode} aria-label={`Remove code ${cart.coupon.code}`}>
          Remove
        </button>
      </div>
    );
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!code.trim()) return;
    setBusy(true);
    setError(await applyCode(code.trim()));
    setBusy(false);
  };

  return (
    <form onSubmit={submit} className="flex flex-col gap-1">
      <label htmlFor={id} className="text-sm font-semibold">
        Coupon code
      </label>
      <div className="flex gap-2">
        <input
          id={id}
          value={code}
          onChange={(e) => {
            setCode(e.target.value.toUpperCase());
            setError(null);
          }}
          autoCapitalize="characters"
          aria-invalid={error ? true : undefined}
          aria-describedby={error ? `${id}-error` : undefined}
          className={`h-11 min-w-0 flex-1 border px-3 text-base uppercase ${error ? "border-sale" : "border-grey-200"}`}
        />
        <Button type="submit" variant="secondary" busy={busy} disabled={!code.trim()}>
          Apply
        </Button>
      </div>
      {error && (
        <p id={`${id}-error`} className="text-sm text-sale">
          {error}
        </p>
      )}
    </form>
  );
}

/** The price breakdown (LLD bag anatomy): MRP, discount on MRP, coupon, delivery, total and "you save". */
export function BagSummary({ cart }: { cart: Cart }) {
  const t = cart.totals;
  const row = "flex justify-between";
  return (
    <dl className="flex flex-col gap-2 text-sm">
      <div className={row}>
        <dt>MRP</dt>
        <dd className="tabular-nums">{formatRupees(t.mrpMinor)}</dd>
      </div>
      {t.saleDiscountMinor > 0 && (
        <div className={row}>
          <dt>Discount on MRP</dt>
          <dd className="text-success tabular-nums">−{formatRupees(t.saleDiscountMinor)}</dd>
        </div>
      )}
      {t.couponDiscountMinor > 0 && (
        <div className={row}>
          <dt>Coupon {cart.coupon?.code}</dt>
          <dd className="text-success tabular-nums">−{formatRupees(t.couponDiscountMinor)}</dd>
        </div>
      )}
      <div className={row}>
        <dt>Delivery</dt>
        <dd className="tabular-nums">{t.shippingMinor === 0 ? <span className="text-success">Free</span> : formatRupees(t.shippingMinor)}</dd>
      </div>
      <div className={`${row} border-t border-grey-200 pt-2 text-base font-semibold`}>
        <dt>Total</dt>
        <dd className="tabular-nums">{formatRupees(t.totalMinor)}</dd>
      </div>
      <p className="text-xs text-grey-500">Inclusive of all taxes</p>
      {t.savingsMinor > 0 && <p className="text-sm font-semibold text-success">You save {formatRupees(t.savingsMinor)} on this order</p>}
    </dl>
  );
}

/**
 * The bag's lines and totals (LLD bag anatomy: size and quantity steppers, free-delivery bar, coupon field, price breakdown,
 * Checkout). <paramref name="compact"/> is the drawer; the page lays the summary out beside the lines on wide screens.
 */
export function BagContents({ compact = false, onNavigate }: { compact?: boolean; onNavigate?: () => void }) {
  const { cart } = useBag();

  if (!cart) {
    return <p className="py-8 text-center text-sm text-grey-500">Loading your bag…</p>;
  }

  if (cart.lines.length === 0) {
    return (
      <div className="flex flex-col items-center gap-4 py-10 text-center">
        <p className="font-display text-xl font-bold uppercase">Your bag is empty</p>
        <p className="text-sm text-grey-500">Find something you like and it will wait for you here.</p>
        <Link href="/new" onClick={onNavigate} className="bg-ink px-6 py-3 text-sm font-semibold tracking-wide text-paper uppercase">
          Shop new arrivals
        </Link>
      </div>
    );
  }

  const checkout = (
    <div className="flex flex-col gap-2">
      <Link
        href="/checkout"
        onClick={(event) => {
          if (!cart.canCheckout) event.preventDefault();
          else onNavigate?.();
        }}
        aria-disabled={!cart.canCheckout}
        className={`flex h-12 items-center justify-center text-sm font-semibold tracking-wide uppercase ${cart.canCheckout ? "bg-ink text-paper" : "cursor-not-allowed bg-grey-200 text-grey-500"}`}
      >
        Checkout · {formatRupees(cart.totals.totalMinor)}
      </Link>
      {!cart.canCheckout && <p className="text-center text-xs text-sale">Fix the items marked in red to continue.</p>}
    </div>
  );

  return (
    <div className={compact ? "flex flex-col gap-4" : "flex flex-col gap-6 lg:grid lg:grid-cols-[minmax(0,1.6fr)_minmax(0,1fr)] lg:items-start lg:gap-10"}>
      <div className="flex flex-col gap-4">
        <FreeShippingBar cart={cart} />
        <ul aria-label="Items in your bag">
          {cart.lines.map((line) => (
            <Line key={line.lineId} line={line} compact={compact} />
          ))}
        </ul>
      </div>
      <div className={`flex flex-col gap-4 ${compact ? "" : "lg:sticky lg:top-20 lg:border lg:border-grey-200 lg:p-5"}`}>
        <CouponField cart={cart} />
        <BagSummary cart={cart} />
        {checkout}
      </div>
    </div>
  );
}
