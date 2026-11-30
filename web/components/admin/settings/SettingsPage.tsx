"use client";

import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { rupeesToMinor } from "../coupons/CouponsPage";
import { Button, Checkbox, TextInput } from "../ui/Form";
import { ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

export type ShippingSettings = { freeAboveMinor: number; feeMinor: number };
export type CodSettings = {
  enabled: boolean;
  maxOrderMinor: number;
  feeMinor: number;
  maxRefusedDeliveries: number;
  maxOrdersPerPhonePerDay: number;
  confirmAboveMinor: number | null;
  confirmFirstOrder: boolean;
};

const rupees = (minor: number | null) => (minor === null ? "" : String(minor / 100));

/** Store settings (owner): the delivery fee rule and the cash on delivery rules. */
export function SettingsPage() {
  const toast = useToast();
  const [error, setError] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false);
  const [shipping, setShipping] = useState({ freeAbove: "", fee: "" });
  const [cod, setCod] = useState({ enabled: true, maxOrder: "", fee: "", maxRefused: "", perDay: "", confirmAbove: "", confirmFirst: false });
  const [shippingErrors, setShippingErrors] = useState<Record<string, string[]>>({});
  const [codErrors, setCodErrors] = useState<Record<string, string[]>>({});

  useEffect(() => {
    api<{ shipping: ShippingSettings; cod: CodSettings }>("/api/v1/admin/settings").then(
      (s) => {
        setShipping({ freeAbove: rupees(s.shipping.freeAboveMinor), fee: rupees(s.shipping.feeMinor) });
        setCod({
          enabled: s.cod.enabled,
          maxOrder: rupees(s.cod.maxOrderMinor),
          fee: rupees(s.cod.feeMinor),
          maxRefused: String(s.cod.maxRefusedDeliveries),
          perDay: String(s.cod.maxOrdersPerPhonePerDay),
          confirmAbove: rupees(s.cod.confirmAboveMinor),
          confirmFirst: s.cod.confirmFirstOrder,
        });
        setLoaded(true);
      },
      (e: unknown) => setError(firstProblem(e, "Settings could not be loaded.")),
    );
  }, []);

  if (error) return <ErrorState message={error} />;
  if (!loaded) return <Loading />;

  const saveShipping = async (event: FormEvent) => {
    event.preventDefault();
    setShippingErrors({});
    try {
      await api("/api/v1/admin/settings/shipping", { method: "PUT", body: { freeAboveMinor: rupeesToMinor(shipping.freeAbove) ?? 0, feeMinor: rupeesToMinor(shipping.fee) ?? 0 } });
      toast.info("Delivery fee saved.");
    } catch (e) {
      setShippingErrors(fieldErrors(e));
      if (!Object.keys(fieldErrors(e)).length) toast.error(firstProblem(e, "The delivery fee could not be saved."));
    }
  };

  const saveCod = async (event: FormEvent) => {
    event.preventDefault();
    setCodErrors({});
    try {
      await api("/api/v1/admin/settings/cod", {
        method: "PUT",
        body: {
          enabled: cod.enabled,
          maxOrderMinor: rupeesToMinor(cod.maxOrder) ?? 0,
          feeMinor: rupeesToMinor(cod.fee) ?? 0,
          maxRefusedDeliveries: Number(cod.maxRefused),
          maxOrdersPerPhonePerDay: Number(cod.perDay),
          confirmAboveMinor: rupeesToMinor(cod.confirmAbove),
          confirmFirstOrder: cod.confirmFirst,
        },
      });
      toast.info("Cash on delivery rules saved.");
    } catch (e) {
      setCodErrors(fieldErrors(e));
      if (!Object.keys(fieldErrors(e)).length) toast.error(firstProblem(e, "The COD rules could not be saved."));
    }
  };

  return (
    <div className="flex max-w-3xl flex-col gap-6">
      <h1 className="text-2xl font-bold">Settings</h1>

      <form onSubmit={saveShipping} className="flex flex-col gap-4 rounded-lg border border-line p-4" noValidate>
        <h2 className="font-bold">Delivery fee</h2>
        <p className="text-sm text-muted">Orders at or above the threshold (after coupons) ship free; smaller orders pay the fee. A threshold of 0 makes delivery always free.</p>
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="Free delivery from (₹)" inputMode="decimal" value={shipping.freeAbove} onChange={(e) => setShipping({ ...shipping, freeAbove: e.target.value })} error={shippingErrors.freeAboveMinor?.[0]} />
          <TextInput label="Delivery fee (₹)" inputMode="decimal" value={shipping.fee} onChange={(e) => setShipping({ ...shipping, fee: e.target.value })} error={shippingErrors.feeMinor?.[0]} />
        </div>
        <div>
          <Button type="submit" variant="primary">
            Save delivery fee
          </Button>
        </div>
      </form>

      <form onSubmit={saveCod} className="flex flex-col gap-4 rounded-lg border border-line p-4" noValidate>
        <h2 className="font-bold">Cash on delivery</h2>
        <Checkbox label="Offer cash on delivery" checked={cod.enabled} onChange={(e) => setCod({ ...cod, enabled: e.target.checked })} />
        <div className="grid gap-3 sm:grid-cols-2">
          <TextInput label="Largest COD order (₹)" inputMode="decimal" value={cod.maxOrder} onChange={(e) => setCod({ ...cod, maxOrder: e.target.value })} error={codErrors.maxOrderMinor?.[0]} hint="Bigger orders must be paid online." />
          <TextInput label="COD fee (₹)" inputMode="decimal" value={cod.fee} onChange={(e) => setCod({ ...cod, fee: e.target.value })} error={codErrors.feeMinor?.[0]} hint="0 for no fee." />
          <TextInput label="Block after refused deliveries" inputMode="numeric" value={cod.maxRefused} onChange={(e) => setCod({ ...cod, maxRefused: e.target.value })} error={codErrors.maxRefusedDeliveries?.[0]} hint="Customers who refused this many COD parcels must pay online." />
          <TextInput label="COD orders per phone per day" inputMode="numeric" value={cod.perDay} onChange={(e) => setCod({ ...cod, perDay: e.target.value })} error={codErrors.maxOrdersPerPhonePerDay?.[0]} />
          <TextInput label="Confirm orders above (₹)" inputMode="decimal" value={cod.confirmAbove} onChange={(e) => setCod({ ...cod, confirmAbove: e.target.value })} error={codErrors.confirmAboveMinor?.[0]} hint="These wait until the customer confirms. Leave empty for none." />
        </div>
        <Checkbox label="Confirm every customer's first COD order" checked={cod.confirmFirst} onChange={(e) => setCod({ ...cod, confirmFirst: e.target.checked })} />
        <div>
          <Button type="submit" variant="primary">
            Save COD rules
          </Button>
        </div>
      </form>
    </div>
  );
}
