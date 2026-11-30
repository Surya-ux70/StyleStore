"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { formatRupees } from "@/lib/format";
import {
  confirmCodOrder,
  fetchOrder,
  ORDER_STATUS_TEXT,
  type OrderDetail,
} from "@/lib/store/checkout";
import { useLocationSearch } from "@/lib/store/location";
import { LoginToContinue } from "../store/LoginToContinue";
import { Button, ButtonLink } from "../ui/Button";
import { Picture } from "../ui/Picture";
import { Skeleton } from "../ui/Skeleton";

/** The order success page (LLD page anatomy): order number, items, totals, delivery address, continue shopping. */
export function OrderSuccess() {
  return (
    <div className="mx-auto max-w-2xl px-4 py-8 md:px-6">
      <LoginToContinue reason="to see your order">
        <Placed />
      </LoginToContinue>
    </div>
  );
}

function Placed() {
  const search = useLocationSearch();
  const number = new URLSearchParams(search).get("order");
  const [order, setOrder] = useState<OrderDetail | null>(null);
  const [failed, setFailed] = useState(false);
  const [confirming, setConfirming] = useState(false);

  useEffect(() => {
    if (!number) return;
    let active = true;
    fetchOrder(number).then(
      (o) => active && setOrder(o),
      () => active && setFailed(true),
    );
    return () => {
      active = false;
    };
  }, [number]);

  if (!number || failed) {
    return (
      <div className="flex flex-col items-start gap-4">
        <p>
          We couldn&apos;t find that order. If you just paid, you&apos;ll get an
          SMS with your order number shortly.
        </p>
        <ButtonLink href="/">Continue shopping</ButtonLink>
      </div>
    );
  }

  if (!order) {
    return <Skeleton className="h-64 w-full" />;
  }

  const waiting = order.status === "awaiting_confirmation";
  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2">
        <p className="text-sm font-semibold tracking-widest text-success uppercase">
          {waiting ? "Almost done" : "Thank you"}
        </p>
        <h1 className="font-display text-[1.75rem] leading-tight font-bold uppercase">
          {waiting ? "Please confirm your order" : "Your order is placed"}
        </h1>
        <p>
          Order number <strong className="font-mono">{order.number}</strong> ·{" "}
          {ORDER_STATUS_TEXT[order.status] ?? order.status}
        </p>
        <p className="text-sm text-grey-500">
          {waiting
            ? "Cash on delivery orders like this one need a quick confirmation before we pack them. Unconfirmed orders are cancelled after 24 hours."
            : "We've sent the details by SMS. We'll tell you when it ships."}
        </p>
        {waiting && (
          <Button
            busy={confirming}
            className="self-start"
            onClick={async () => {
              setConfirming(true);
              try {
                const result = await confirmCodOrder(order.number);
                setOrder({ ...order, status: result.status });
              } finally {
                setConfirming(false);
              }
            }}
          >
            Confirm my order
          </Button>
        )}
      </div>

      <ul
        className="flex flex-col divide-y divide-grey-200 border-y border-grey-200"
        aria-label="Items in this order"
      >
        {order.items.map((item) => (
          <li key={`${item.sku}`} className="flex gap-3 py-3">
            <div className="w-16 shrink-0">
              <Picture
                keys={item.image?.variants ?? null}
                variants={["thumb", "card"]}
                sizes="64px"
                alt=""
              />
            </div>
            <div className="flex flex-1 justify-between gap-3 text-sm">
              <div>
                {item.slug ? (
                  <Link
                    href={`/products/${item.slug}`}
                    className="font-medium hover:underline"
                  >
                    {item.title}
                  </Link>
                ) : (
                  <span className="font-medium">{item.title}</span>
                )}
                <p className="text-grey-500">
                  {item.colour} · Size {item.size} · Qty {item.quantity}
                </p>
              </div>
              <span className="tabular-nums">
                {formatRupees(item.lineTotalMinor)}
              </span>
            </div>
          </li>
        ))}
      </ul>

      <dl className="flex flex-col gap-1 text-sm">
        {order.totals.discountMinor > 0 && (
          <div className="flex justify-between">
            <dt>Discount{order.couponCode ? ` (${order.couponCode})` : ""}</dt>
            <dd className="text-success tabular-nums">
              −{formatRupees(order.totals.discountMinor)}
            </dd>
          </div>
        )}
        <div className="flex justify-between">
          <dt>Delivery</dt>
          <dd className="tabular-nums">
            {order.totals.shippingMinor === 0
              ? "Free"
              : formatRupees(order.totals.shippingMinor)}
          </dd>
        </div>
        {order.totals.codFeeMinor > 0 && (
          <div className="flex justify-between">
            <dt>Cash on delivery fee</dt>
            <dd className="tabular-nums">
              {formatRupees(order.totals.codFeeMinor)}
            </dd>
          </div>
        )}
        <div className="flex justify-between border-t border-grey-200 pt-2 text-base font-semibold">
          <dt>
            {order.paymentMethod === "cod" ? "To pay on delivery" : "Paid"}
          </dt>
          <dd className="tabular-nums">
            {formatRupees(order.totals.totalMinor)}
          </dd>
        </div>
        <p className="text-xs text-grey-500">
          Includes GST of {formatRupees(order.totals.taxMinor)}
        </p>
      </dl>

      <div className="text-sm">
        <h2 className="mb-1 font-semibold">Delivering to</h2>
        <p>
          {order.address.name}, {order.address.line1}
          {order.address.line2 ? `, ${order.address.line2}` : ""},{" "}
          {order.address.city}, {order.address.state} {order.address.pincode}
        </p>
      </div>

      <ButtonLink href="/" variant="secondary" className="self-start">
        Continue shopping
      </ButtonLink>
    </div>
  );
}
