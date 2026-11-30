"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { analytics, rupees } from "@/lib/analytics";
import { ApiError } from "@/lib/api";
import { formatDeliveryRange, formatRupees } from "@/lib/format";
import { formatIndianMobile } from "@/lib/phone";
import {
  addressLine,
  createAddress,
  fetchAddresses,
  type Address,
} from "@/lib/store/addresses";
import {
  confirmCheckout,
  FAKE_KEY_ID,
  newKey,
  startCheckout,
  type CheckoutSession,
  type PaymentMethod,
  type PaymentProof,
} from "@/lib/store/checkout";
import { checkPincode } from "@/lib/store/client";
import type { Serviceability } from "@/lib/store/types";
import { AddressForm } from "../account/AddressForm";
import { BagSummary } from "../bag/BagContents";
import { useBag } from "../bag/BagProvider";
import { useCustomer } from "../store/CustomerProvider";
import { LoginToContinue } from "../store/LoginToContinue";
import { Button } from "../ui/Button";
import { Skeleton } from "../ui/Skeleton";
import { FakePaySheet } from "./FakePaySheet";
import { payWithRazorpay } from "./razorpay";

/** How many times a "payment still being confirmed" answer is retried (every 3 seconds) before telling the shopper to wait. */
const PENDING_TRIES = 10;

/**
 * The single checkout page (LLD page anatomy; Build Plan M5): sign in by OTP if needed → delivery address (saved, or new
 * with pincode auto-fill) and delivery estimate → payment (UPI, cards, net banking, wallets via Razorpay first; then cash on
 * delivery) → place order. Prices come from the server's checkout session; the page only shows them.
 */
export function CheckoutPage() {
  return (
    <div className="mx-auto max-w-store px-4 py-6 md:px-6">
      <h1 className="mb-6 font-display text-[1.75rem] font-bold uppercase">
        Checkout
      </h1>
      <LoginToContinue reason="to check out">
        <Checkout />
      </LoginToContinue>
    </div>
  );
}

function Checkout() {
  const router = useRouter();
  const { customer } = useCustomer();
  const bag = useBag();
  const cart = bag.cart;
  const [addresses, setAddresses] = useState<Address[] | null>(null);
  const [addressId, setAddressId] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [delivery, setDelivery] = useState<{
    pincode: string;
    answer: Serviceability | null;
  } | null>(null);
  const [method, setMethod] = useState<PaymentMethod>("prepaid");
  const [session, setSession] = useState<CheckoutSession | null>(null);
  const [stage, setStage] = useState<
    "form" | "review" | "paying" | "fake" | "pending"
  >("form");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ text: string; toBag?: boolean } | null>(
    null,
  );
  const begun = useRef(false);

  useEffect(() => {
    let active = true;
    fetchAddresses().then(
      (items) => {
        if (!active) return;
        setAddresses(items);
        setAddressId(
          (current) =>
            current ??
            items.find((a) => a.isDefault)?.id ??
            items[0]?.id ??
            null,
        );
        setAdding(items.length === 0);
      },
      () => active && setAddresses([]),
    );
    return () => {
      active = false;
    };
  }, [customer?.id]);

  const address = addresses?.find((a) => a.id === addressId) ?? null;

  // Delivery estimate and COD availability for the chosen address (the same check as the product page).
  useEffect(() => {
    if (!address) return;
    let active = true;
    const pincode = address.pincode;
    checkPincode(pincode).then(
      (answer) => active && setDelivery({ pincode, answer }),
      () => active && setDelivery({ pincode, answer: null }),
    );
    return () => {
      active = false;
    };
  }, [address]);

  useEffect(() => {
    if (cart && cart.lines.length > 0 && !begun.current) {
      begun.current = true;
      analytics.beginCheckout(
        rupees(cart.totals.totalMinor),
        cart.lines.map((l) => ({
          item_id: l.productId,
          item_name: l.title,
          price: rupees(l.unitPriceMinor),
          item_variant: `${l.colour} / ${l.size}`,
          quantity: l.quantity,
        })),
      );
    }
  }, [cart]);

  if (!cart || addresses === null) {
    return <Skeleton className="h-64 w-full" />;
  }

  if (cart.lines.length === 0 && stage === "form") {
    return (
      <div className="flex flex-col items-start gap-4">
        <p>Your bag is empty.</p>
        <Link href="/new" className="underline">
          Shop new arrivals
        </Link>
      </div>
    );
  }

  const answer =
    delivery && address && delivery.pincode === address.pincode
      ? delivery.answer
      : null;
  const notServiceable = answer !== null && !answer.serviceable;
  const codBlocked = answer !== null && !answer.cod;
  const chosenMethod: PaymentMethod = codBlocked ? "prepaid" : method;

  const fail = async (e: unknown) => {
    const problem = e instanceof ApiError ? e.problem : null;
    const toBag =
      problem?.code === "OUT_OF_STOCK" ||
      problem?.code === "PRICE_CHANGED" ||
      problem?.code === "CHECKOUT_EXPIRED" ||
      problem?.code === "COUPON_INVALID";
    setError({
      text: problem?.title ?? "Something went wrong. Please try again.",
      toBag,
    });
    if (toBag) await bag.reload();
    setStage("form");
    setSession(null);
  };

  const finish = async (
    s: CheckoutSession,
    proof: PaymentProof | Record<string, never>,
  ) => {
    for (let attempt = 0; attempt < PENDING_TRIES; attempt++) {
      const result = await confirmCheckout(s.sessionId, proof, newKey());
      if (result.orderNumber) {
        analytics.purchase(
          result.orderNumber,
          rupees(s.totals.totalMinor),
          s.lines.map((l) => ({
            item_id: l.productId,
            item_name: l.title,
            price: rupees(l.unitPriceMinor),
            item_variant: `${l.colour} / ${l.size}`,
            quantity: l.quantity,
          })),
        );
        await bag.reload();
        router.push(
          `/checkout/success?order=${encodeURIComponent(result.orderNumber)}`,
        );
        return;
      }

      setStage("pending");
      await new Promise((r) => setTimeout(r, 3000));
    }

    setError({
      text: "Your payment is still being confirmed. You'll get an SMS with your order number within 15 minutes; please don't pay again.",
    });
  };

  const pay = async (s: CheckoutSession) => {
    if (!s.razorpay) return;
    if (s.razorpay.keyId === FAKE_KEY_ID) {
      setStage("fake");
      return;
    }

    setStage("paying");
    try {
      const result = await payWithRazorpay(s.razorpay);
      if (result.kind === "paid") {
        await finish(s, result.proof);
      } else {
        setStage("review");
        setError({
          text:
            result.kind === "failed"
              ? `${result.reason} Your items are held for 15 minutes; you can try again.`
              : "Payment not completed. Your items are held for 15 minutes; you can try again.",
        });
      }
    } catch (e) {
      await fail(e);
    }
  };

  const placeOrder = async () => {
    if (!address) return;
    setBusy(true);
    setError(null);
    analytics.addPaymentInfo(rupees(cart.totals.totalMinor), chosenMethod);
    try {
      // The total the shopper is looking at: if the server's differs, it answers PRICE_CHANGED instead of charging.
      const started = await startCheckout(
        {
          addressId: address.id,
          paymentMethod: chosenMethod,
          expectedTotalMinor:
            chosenMethod === "prepaid" ? cart.totals.totalMinor : undefined,
        },
        newKey(),
      );
      setSession(started);
      if (chosenMethod === "cod") {
        // COD may add a fee or need confirmation: show the final total first unless nothing changed.
        if (
          started.totals.codFeeMinor > 0 ||
          started.totals.totalMinor !== cart.totals.totalMinor
        )
          setStage("review");
        else await finish(started, {});
      } else {
        await pay(started);
      }
    } catch (e) {
      await fail(e);
    } finally {
      setBusy(false);
    }
  };

  const totals = session?.totals;
  const placeLabel =
    chosenMethod === "cod"
      ? `Place order · ${formatRupees(cart.totals.totalMinor)}`
      : `Pay ${formatRupees(cart.totals.totalMinor)}`;

  return (
    <div className="flex flex-col gap-8 lg:grid lg:grid-cols-[minmax(0,1.5fr)_minmax(0,1fr)] lg:items-start lg:gap-10">
      <div className="flex flex-col gap-8">
        <section
          aria-labelledby="contact-title"
          className="flex flex-col gap-1"
        >
          <h2
            id="contact-title"
            className="text-sm font-semibold tracking-wide uppercase"
          >
            1. Contact
          </h2>
          <p className="text-sm">
            Signed in as {customer ? formatIndianMobile(customer.phone) : ""}.
            Order updates come by SMS{customer?.email ? " and email" : ""}.
          </p>
        </section>

        <section
          aria-labelledby="address-title"
          className="flex flex-col gap-3"
        >
          <h2
            id="address-title"
            className="text-sm font-semibold tracking-wide uppercase"
          >
            2. Delivery address
          </h2>
          {addresses.length > 0 && !adding && (
            <fieldset className="flex flex-col gap-2">
              <legend className="sr-only">Choose a delivery address</legend>
              {addresses.map((a) => (
                <label
                  key={a.id}
                  className={`flex cursor-pointer gap-3 border p-3 text-sm ${a.id === addressId ? "border-ink" : "border-grey-200"}`}
                >
                  <input
                    type="radio"
                    name="address"
                    value={a.id}
                    checked={a.id === addressId}
                    onChange={() => setAddressId(a.id)}
                    className="mt-1 h-4 w-4"
                    disabled={stage !== "form"}
                  />
                  <span>
                    <span className="font-semibold">{a.name}</span> · {a.phone}
                    <span className="block text-grey-500">
                      {addressLine(a)}
                    </span>
                  </span>
                </label>
              ))}
            </fieldset>
          )}
          {adding ? (
            <AddressForm
              showDefault={false}
              submitLabel="Deliver here"
              onCancel={
                addresses.length > 0 ? () => setAdding(false) : undefined
              }
              onSave={async (input) => {
                const created = await createAddress(input);
                setAddresses(await fetchAddresses());
                setAddressId(created.id);
                setAdding(false);
              }}
            />
          ) : (
            stage === "form" && (
              <button
                type="button"
                className="self-start text-sm underline"
                onClick={() => setAdding(true)}
              >
                Add a new address
              </button>
            )
          )}
          {address && answer && (
            <p
              className={`text-sm ${notServiceable ? "text-sale" : "text-success"}`}
              role="status"
            >
              {notServiceable
                ? `We don't deliver to ${address.pincode} yet. Choose another address.`
                : answer.etaFrom && answer.etaTo
                  ? `Delivery by ${formatDeliveryRange(answer.etaFrom, answer.etaTo)}`
                  : "We deliver here"}
            </p>
          )}
        </section>

        <section
          aria-labelledby="payment-title"
          className="flex flex-col gap-3"
        >
          <h2
            id="payment-title"
            className="text-sm font-semibold tracking-wide uppercase"
          >
            3. Payment
          </h2>
          <fieldset className="flex flex-col gap-2">
            <legend className="sr-only">Choose how to pay</legend>
            <label
              className={`flex cursor-pointer gap-3 border p-3 text-sm ${chosenMethod === "prepaid" ? "border-ink" : "border-grey-200"}`}
            >
              <input
                type="radio"
                name="method"
                value="prepaid"
                checked={chosenMethod === "prepaid"}
                onChange={() => setMethod("prepaid")}
                className="mt-1 h-4 w-4"
                disabled={stage !== "form"}
              />
              <span>
                <span className="font-semibold">Pay online</span>
                <span className="block text-grey-500">
                  UPI, cards, net banking and wallets, through Razorpay
                </span>
              </span>
            </label>
            <label
              className={`flex gap-3 border p-3 text-sm ${codBlocked ? "cursor-not-allowed text-grey-500" : "cursor-pointer"} ${chosenMethod === "cod" ? "border-ink" : "border-grey-200"}`}
            >
              <input
                type="radio"
                name="method"
                value="cod"
                checked={chosenMethod === "cod"}
                onChange={() => setMethod("cod")}
                className="mt-1 h-4 w-4"
                disabled={codBlocked || stage !== "form"}
              />
              <span>
                <span className="font-semibold">Cash on delivery</span>
                <span className="block text-grey-500">
                  {codBlocked
                    ? "Not available for this pincode"
                    : "Pay when it arrives. A small COD fee may apply."}
                </span>
              </span>
            </label>
          </fieldset>
          {chosenMethod === "cod" && (
            <p className="text-sm text-success">
              Pay online instead and skip the COD fee; your order is packed
              sooner too.
            </p>
          )}
        </section>
      </div>

      <aside
        aria-labelledby="summary-title"
        className="flex flex-col gap-4 lg:sticky lg:top-20 lg:border lg:border-grey-200 lg:p-5"
      >
        <h2
          id="summary-title"
          className="text-sm font-semibold tracking-wide uppercase"
        >
          Order summary
        </h2>
        <ul className="flex flex-col gap-1 text-sm">
          {cart.lines.map((l) => (
            <li key={l.lineId} className="flex justify-between gap-3">
              <span>
                {l.title} · {l.size} × {l.quantity}
              </span>
              <span className="tabular-nums">
                {formatRupees(l.unitPriceMinor * l.quantity)}
              </span>
            </li>
          ))}
        </ul>
        <BagSummary cart={cart} />
        {totals && totals.codFeeMinor > 0 && (
          <div className="flex justify-between text-sm">
            <span>Cash on delivery fee</span>
            <span className="tabular-nums">
              {formatRupees(totals.codFeeMinor)}
            </span>
          </div>
        )}

        {error && (
          <div
            role="alert"
            className="border border-sale p-3 text-sm text-sale"
          >
            {error.text}
            {error.toBag && (
              <>
                {" "}
                <Link href="/bag" className="underline">
                  Review your bag
                </Link>
              </>
            )}
          </div>
        )}

        {stage === "review" && session ? (
          <div className="flex flex-col gap-2">
            {session.paymentMethod === "cod" ? (
              <>
                <p className="text-sm">
                  Total to pay on delivery:{" "}
                  <strong>{formatRupees(session.totals.totalMinor)}</strong>
                  {session.requiresConfirmation &&
                    " We'll ask you to confirm this order by SMS before we pack it."}
                </p>
                <Button
                  size="lg"
                  block
                  busy={busy}
                  onClick={() => finish(session, {}).catch(fail)}
                >
                  Confirm order
                </Button>
              </>
            ) : (
              <Button size="lg" block onClick={() => pay(session)}>
                Pay {formatRupees(session.totals.totalMinor)}
              </Button>
            )}
            <button
              type="button"
              className="text-sm underline"
              onClick={() => {
                setStage("form");
                setSession(null);
              }}
            >
              Change address or payment
            </button>
          </div>
        ) : stage === "pending" ? (
          <p role="status" className="text-sm">
            Confirming your payment… please don&apos;t close this page.
          </p>
        ) : (
          <Button
            size="lg"
            block
            busy={busy || stage === "paying"}
            disabled={!address || notServiceable || !cart.canCheckout || adding}
            onClick={placeOrder}
          >
            {placeLabel}
          </Button>
        )}
        <p className="text-xs text-grey-500">
          By placing the order you agree to our terms and the returns policy.
        </p>
      </aside>

      {stage === "fake" && session?.razorpay && (
        <FakePaySheet
          order={session.razorpay}
          onClose={() => {
            setStage("review");
            setError({
              text: "Payment not completed. Your items are held for 15 minutes; you can try again.",
            });
          }}
          onPaid={(proof) => finish(session, proof).catch(fail)}
        />
      )}
    </div>
  );
}
