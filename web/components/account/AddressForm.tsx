"use client";

import { useId, useState, type FormEvent, type InputHTMLAttributes } from "react";
import { ApiError } from "@/lib/api";
import { EMPTY_ADDRESS, INDIAN_STATES, validateAddress, type Address, type AddressInput } from "@/lib/store/addresses";
import { checkPincode } from "@/lib/store/client";
import { Button } from "../ui/Button";

type Props = {
  initial?: Address | null;
  /** Sends the address; throw an ApiError with field errors to show them. */
  onSave: (input: AddressInput) => Promise<void>;
  onCancel?: () => void;
  submitLabel?: string;
  /** Offer "make this my default" (hidden for a first address, which always is). */
  showDefault?: boolean;
};

function Field({ label, error, ...props }: { label: string; error?: string } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  return (
    <div className="flex flex-col gap-1 text-sm">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        aria-invalid={error ? true : undefined}
        aria-describedby={error ? `${id}-error` : undefined}
        className={`rounded-md border px-3 py-3 text-base outline-none focus:border-ink ${error ? "border-sale" : "border-grey-200"}`}
        {...props}
      />
      {error && (
        <p id={`${id}-error`} className="text-sale">
          {error}
        </p>
      )}
    </div>
  );
}

/**
 * Address form (Build Plan M5: 6-digit pincode and 10-digit mobile checks; LLD checkout: pincode auto-fill). Typing a
 * pincode fills in the city and state from the delivery check; the shopper can still change them.
 */
export function AddressForm({ initial, onSave, onCancel, submitLabel = "Save address", showDefault = true }: Props) {
  const stateId = useId();
  const [form, setForm] = useState<AddressInput>(
    initial ? { ...initial, line2: initial.line2 ?? "", landmark: initial.landmark ?? "", isDefault: initial.isDefault } : EMPTY_ADDRESS,
  );
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);

  const set = (field: keyof AddressInput) => (event: { target: { value: string } }) => setForm((f) => ({ ...f, [field]: event.target.value }));

  const pincodeChanged = (value: string) => {
    const pincode = value.replace(/\D/g, "").slice(0, 6);
    setForm((f) => ({ ...f, pincode }));
    setNotice(null);
    if (pincode.length !== 6) return;
    checkPincode(pincode).then(
      (answer) => {
        setForm((f) => (f.pincode !== pincode ? f : { ...f, city: answer.city ?? f.city, stateCode: answer.stateCode ?? f.stateCode }));
        if (!answer.serviceable) setNotice("We don't deliver to this pincode yet.");
      },
      () => undefined,
    );
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const found = validateAddress(form);
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    setBusy(true);
    try {
      await onSave({ ...form, name: form.name.trim(), line1: form.line1.trim(), city: form.city.trim() });
    } catch (e) {
      if (e instanceof ApiError && e.problem.errors) {
        setErrors(Object.fromEntries(Object.entries(e.problem.errors).map(([k, v]) => [k, v[0]])));
      } else {
        setErrors({ form: e instanceof ApiError ? e.problem.title : "The address could not be saved. Please try again." });
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <form onSubmit={submit} className="flex flex-col gap-4" noValidate>
      <Field label="Full name" autoComplete="name" value={form.name} onChange={set("name")} error={errors.name} />
      <Field label="Mobile number" type="tel" inputMode="numeric" autoComplete="tel-national" value={form.phone} onChange={set("phone")} error={errors.phone} />
      <Field label="Pincode" inputMode="numeric" autoComplete="postal-code" value={form.pincode} onChange={(e) => pincodeChanged(e.target.value)} error={errors.pincode} />
      {notice && (
        <p role="status" className="-mt-2 text-sm text-sale">
          {notice}
        </p>
      )}
      <Field label="House number, building and street" autoComplete="address-line1" value={form.line1} onChange={set("line1")} error={errors.line1} />
      <Field label="Area or locality (optional)" autoComplete="address-line2" value={form.line2} onChange={set("line2")} error={errors.line2} />
      <Field label="Landmark (optional)" value={form.landmark} onChange={set("landmark")} error={errors.landmark} />
      <div className="grid grid-cols-2 gap-3">
        <Field label="Town or city" autoComplete="address-level2" value={form.city} onChange={set("city")} error={errors.city} />
        <div className="flex flex-col gap-1 text-sm">
          <label htmlFor={stateId}>State</label>
          <select
            id={stateId}
            autoComplete="address-level1"
            value={form.stateCode}
            onChange={set("stateCode")}
            aria-invalid={errors.stateCode ? true : undefined}
            className={`rounded-md border bg-paper px-3 py-3 text-base ${errors.stateCode ? "border-sale" : "border-grey-200"}`}
          >
            <option value="">Choose</option>
            {INDIAN_STATES.map((s) => (
              <option key={s.code} value={s.code}>
                {s.name}
              </option>
            ))}
          </select>
          {errors.stateCode && <p className="text-sale">{errors.stateCode}</p>}
        </div>
      </div>
      {showDefault && (
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={form.isDefault ?? false} onChange={(e) => setForm((f) => ({ ...f, isDefault: e.target.checked }))} className="h-5 w-5" />
          Make this my default address
        </label>
      )}
      {errors.form && (
        <p role="alert" className="text-sm text-sale">
          {errors.form}
        </p>
      )}
      <div className="flex gap-3">
        <Button type="submit" disabled={busy} className="flex-1">
          {busy ? "Saving…" : submitLabel}
        </Button>
        {onCancel && (
          <Button type="button" variant="secondary" onClick={onCancel}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}
