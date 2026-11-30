"use client";

import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { formatRupees } from "@/lib/format";
import { StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, Select, TextInput } from "../ui/Form";
import { Modal } from "../ui/Modal";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

export type AdminCoupon = {
  code: string;
  kind: "percent" | "flat" | "free_shipping" | "bxgy";
  value: number;
  buy: number | null;
  get: number | null;
  description: string;
  minCartMinor: number | null;
  maxDiscountMinor: number | null;
  startsAt: string | null;
  endsAt: string | null;
  usageLimit: number | null;
  perCustomerLimit: number | null;
  usedCount: number;
  isActive: boolean;
  status: "active" | "paused" | "scheduled" | "expired" | "used_up";
  createdAt: string;
};

type CouponUsage = { code: string; usedCount: number; discountTotalMinor: number; orders: { orderId: string; orderNumber: string | null; customerId: string; discountMinor: number; redeemedAt: string }[] };

const KINDS = [
  { value: "percent", label: "Percent off" },
  { value: "flat", label: "Amount off" },
  { value: "free_shipping", label: "Free delivery" },
  { value: "bxgy", label: "Buy X get Y" },
];

const STATUS_LABELS: Record<AdminCoupon["status"], string> = { active: "Active", paused: "Paused", scheduled: "Scheduled", expired: "Expired", used_up: "Used up" };

const EMPTY_FORM = { code: "", kind: "percent", value: "", buy: "2", get: "1", minCart: "", maxDiscount: "", startsAt: "", endsAt: "", usageLimit: "", perCustomerLimit: "" };

/** Whole rupees typed by the admin → paise, or null when the field is empty. */
export function rupeesToMinor(text: string): number | null {
  const value = Number(text.replace(/[₹,\s]/g, ""));
  return text.trim() === "" || !Number.isFinite(value) ? null : Math.round(value * 100);
}

/** The body POST /admin/coupons expects, from the form's text fields. */
export function couponBody(form: typeof EMPTY_FORM) {
  const whole = (text: string) => (text.trim() === "" ? null : Number(text));
  const when = (text: string) => (text ? new Date(text).toISOString() : null);
  return {
    code: form.code.trim(),
    kind: form.kind,
    value: form.kind === "flat" ? rupeesToMinor(form.value) : form.kind === "free_shipping" ? 0 : whole(form.value),
    buy: form.kind === "bxgy" ? whole(form.buy) : null,
    get: form.kind === "bxgy" ? whole(form.get) : null,
    minCartMinor: rupeesToMinor(form.minCart),
    maxDiscountMinor: form.kind === "percent" ? rupeesToMinor(form.maxDiscount) : null,
    startsAt: when(form.startsAt),
    endsAt: when(form.endsAt),
    usageLimit: whole(form.usageLimit),
    perCustomerLimit: whole(form.perCustomerLimit),
  };
}

const dateText = (iso: string | null) => (iso ? new Date(iso).toLocaleString("en-IN", { dateStyle: "medium", timeStyle: "short" }) : "—");

/** Coupons (owner): list with status and use, create, pause or resume, and a usage report per code. */
export function CouponsPage() {
  const toast = useToast();
  const confirm = useConfirm();
  const [coupons, setCoupons] = useState<AdminCoupon[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [form, setForm] = useState(EMPTY_FORM);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [usage, setUsage] = useState<CouponUsage | null>(null);

  useEffect(() => {
    api<{ items: AdminCoupon[] }>("/api/v1/admin/coupons").then(({ items }) => setCoupons(items), (e: unknown) => setError(firstProblem(e, "Coupons could not be loaded.")));
  }, []);

  if (error) return <ErrorState message={error} />;
  if (!coupons) return <Loading />;

  const set = (field: keyof typeof EMPTY_FORM) => (event: { target: { value: string } }) => setForm((f) => ({ ...f, [field]: event.target.value }));

  const create = async (event: FormEvent) => {
    event.preventDefault();
    setErrors({});
    try {
      const created = await api<AdminCoupon>("/api/v1/admin/coupons", { method: "POST", body: couponBody(form) });
      setCoupons([created, ...coupons]);
      setForm(EMPTY_FORM);
      toast.info(`${created.code} created.`);
    } catch (e) {
      setErrors(fieldErrors(e));
      if (!Object.keys(fieldErrors(e)).length) toast.error(firstProblem(e, "The coupon could not be created."));
    }
  };

  const toggle = async (coupon: AdminCoupon) => {
    const pausing = coupon.isActive;
    const ok = await confirm({
      title: `${pausing ? "Pause" : "Resume"} ${coupon.code}?`,
      message: pausing ? "Shoppers can no longer use it. Bags that have it show that it stopped working." : "Shoppers can use it again.",
      confirmLabel: pausing ? "Pause" : "Resume",
      danger: pausing,
    });
    if (!ok) return;
    try {
      const updated = await api<AdminCoupon>(`/api/v1/admin/coupons/${encodeURIComponent(coupon.code)}`, { method: "PATCH", body: { isActive: !pausing } });
      setCoupons((all) => all?.map((c) => (c.code === updated.code ? updated : c)) ?? null);
      toast.info(pausing ? "Paused." : "Resumed.");
    } catch (e) {
      toast.error(firstProblem(e, "That did not work."));
    }
  };

  const showUsage = async (coupon: AdminCoupon) => {
    try {
      setUsage(await api<CouponUsage>(`/api/v1/admin/coupons/${encodeURIComponent(coupon.code)}/usage`));
    } catch (e) {
      toast.error(firstProblem(e, "The usage report could not be loaded."));
    }
  };

  const valueLabel = form.kind === "percent" ? "Percent off" : form.kind === "flat" ? "Amount off (₹)" : "Discount on the free items (%)";

  return (
    <div className="flex max-w-6xl flex-col gap-6">
      <h1 className="text-2xl font-bold">Coupons</h1>
      {coupons.length === 0 ? (
        <EmptyState title="No coupons yet">Create the first one below.</EmptyState>
      ) : (
        <div className="overflow-x-auto rounded-lg border border-line">
          <table className="w-full text-sm">
            <caption className="sr-only">Coupons</caption>
            <thead className="bg-neutral-50 text-left text-xs uppercase text-muted">
              <tr>
                <th scope="col" className="px-3 py-2">Code</th>
                <th scope="col" className="px-3 py-2">Offer</th>
                <th scope="col" className="px-3 py-2">Status</th>
                <th scope="col" className="px-3 py-2">Used</th>
                <th scope="col" className="px-3 py-2">Runs</th>
                <th scope="col" className="px-3 py-2">Actions</th>
              </tr>
            </thead>
            <tbody>
              {coupons.map((coupon) => (
                <tr key={coupon.code} className="border-t border-line">
                  <th scope="row" className="px-3 py-2 text-left font-mono font-semibold">
                    {coupon.code}
                  </th>
                  <td className="px-3 py-2">
                    {coupon.description}
                    {coupon.perCustomerLimit && <span className="block text-xs text-muted">{coupon.perCustomerLimit} per customer</span>}
                  </td>
                  <td className="px-3 py-2">
                    <StatusBadge status={coupon.status} label={STATUS_LABELS[coupon.status]} />
                  </td>
                  <td className="px-3 py-2 tabular-nums">
                    {coupon.usedCount}
                    {coupon.usageLimit ? ` / ${coupon.usageLimit}` : ""}
                  </td>
                  <td className="px-3 py-2 text-muted">
                    {dateText(coupon.startsAt)} to {dateText(coupon.endsAt)}
                  </td>
                  <td className="px-3 py-2">
                    <span className="flex flex-wrap gap-3">
                      <button type="button" className={coupon.isActive ? "text-sale underline" : "underline"} onClick={() => toggle(coupon)}>
                        {coupon.isActive ? "Pause" : "Resume"}
                      </button>
                      <button type="button" className="underline" onClick={() => showUsage(coupon)}>
                        Usage
                      </button>
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <form onSubmit={create} className="flex max-w-3xl flex-col gap-4 rounded-lg border border-dashed border-line p-4" noValidate>
        <h2 className="font-bold">New coupon</h2>
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="Code" value={form.code} onChange={set("code")} error={errors.code?.[0]} hint="Letters, numbers and dashes; shoppers can type it in any case." autoCapitalize="characters" />
          <Select label="Type" value={form.kind} onChange={set("kind")} error={errors.kind?.[0]} options={KINDS} />
          {form.kind !== "free_shipping" && <TextInput label={valueLabel} inputMode="decimal" value={form.value} onChange={set("value")} error={errors.value?.[0]} hint={form.kind === "bxgy" ? "100 makes them free." : undefined} />}
          {form.kind === "bxgy" && (
            <div className="grid grid-cols-2 gap-3">
              <TextInput label="Buy" inputMode="numeric" value={form.buy} onChange={set("buy")} error={errors.buy?.[0]} />
              <TextInput label="Get" inputMode="numeric" value={form.get} onChange={set("get")} />
            </div>
          )}
          {form.kind === "percent" && <TextInput label="Maximum discount (₹)" inputMode="decimal" value={form.maxDiscount} onChange={set("maxDiscount")} error={errors.maxDiscountMinor?.[0]} hint="Leave empty for no cap." />}
          <TextInput label="Minimum order (₹)" inputMode="decimal" value={form.minCart} onChange={set("minCart")} error={errors.minCartMinor?.[0]} hint="Before the coupon. Leave empty for none." />
          <TextInput label="Starts" type="datetime-local" value={form.startsAt} onChange={set("startsAt")} error={errors.startsAt?.[0]} hint="Leave empty to start now." />
          <TextInput label="Ends" type="datetime-local" value={form.endsAt} onChange={set("endsAt")} error={errors.endsAt?.[0]} hint="Leave empty to run until paused." />
          <TextInput label="Total uses" inputMode="numeric" value={form.usageLimit} onChange={set("usageLimit")} error={errors.usageLimit?.[0]} hint="Leave empty for no limit." />
          <TextInput label="Uses per customer" inputMode="numeric" value={form.perCustomerLimit} onChange={set("perCustomerLimit")} error={errors.perCustomerLimit?.[0]} hint="Leave empty for no limit." />
        </div>
        <div>
          <Button type="submit" variant="primary" disabled={!form.code.trim()}>
            Create coupon
          </Button>
        </div>
      </form>

      {usage && (
        <Modal title={`${usage.code} usage`} onClose={() => setUsage(null)}>
          <p className="mb-3 text-sm">
            Used {usage.usedCount} {usage.usedCount === 1 ? "time" : "times"}, {formatRupees(usage.discountTotalMinor)} given in discounts.
          </p>
          {usage.orders.length === 0 ? (
            <p className="text-sm text-muted">No orders have used it yet.</p>
          ) : (
            <table className="w-full text-sm">
              <caption className="sr-only">Orders that used {usage.code}</caption>
              <thead className="text-left text-xs uppercase text-muted">
                <tr>
                  <th scope="col" className="py-1">Order</th>
                  <th scope="col" className="py-1">Discount</th>
                  <th scope="col" className="py-1">When</th>
                </tr>
              </thead>
              <tbody>
                {usage.orders.map((o) => (
                  <tr key={o.orderId} className="border-t border-line">
                    <td className="py-1 font-mono">{o.orderNumber ?? o.orderId.slice(0, 8)}</td>
                    <td className="py-1 tabular-nums">{formatRupees(o.discountMinor)}</td>
                    <td className="py-1 text-muted">{dateText(o.redeemedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Modal>
      )}
    </div>
  );
}
