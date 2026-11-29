"use client";

import { useEffect, useId, useState, type FormEvent } from "react";
import { ApiError } from "@/lib/api";
import { formatDeliveryRange } from "@/lib/format";
import { checkPincode } from "@/lib/store/client";
import type { Serviceability } from "@/lib/store/types";
import { TruckIcon } from "../store/icons";

const STORAGE_KEY = "ss_pincode";

function remembered(): string | null {
  try {
    return window.localStorage.getItem(STORAGE_KEY);
  } catch {
    return null;
  }
}

function remember(pincode: string) {
  try {
    window.localStorage.setItem(STORAGE_KEY, pincode);
  } catch {
    // private mode or storage blocked: the check still works, it just is not remembered
  }
}

/**
 * Pincode check (LLD page anatomy): delivery dates and whether cash on delivery is available. The last pincode is
 * remembered on this device and checked again on the next product page.
 */
export function PincodeCheck() {
  const inputId = useId();
  const [pincode, setPincode] = useState("");
  const [result, setResult] = useState<Serviceability | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const check = (value: string) => {
    setBusy(true);
    setError(null);
    checkPincode(value)
      .then((answer) => {
        setResult(answer);
        remember(value);
      })
      .catch((e: unknown) => {
        setResult(null);
        setError(e instanceof ApiError && e.code === "VALIDATION_FAILED" ? "Enter a valid 6-digit pincode." : "Delivery dates are not available right now. Try again in a minute.");
      })
      .finally(() => setBusy(false));
  };

  useEffect(() => {
    const saved = remembered();
    if (!saved || !/^[1-9]\d{5}$/.test(saved)) {
      return;
    }

    let active = true;
    checkPincode(saved)
      .then((answer) => {
        if (active) {
          setPincode(saved);
          setResult(answer);
        }
      })
      .catch(() => undefined);
    return () => {
      active = false;
    };
  }, []);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const value = pincode.trim();
    if (!/^[1-9]\d{5}$/.test(value)) {
      setResult(null);
      setError("Enter a valid 6-digit pincode.");
      return;
    }

    check(value);
  };

  return (
    <section aria-labelledby={`${inputId}-title`} className="border border-grey-200 p-4">
      <h2 id={`${inputId}-title`} className="mb-3 flex items-center gap-2 text-sm font-semibold uppercase">
        <TruckIcon className="h-5 w-5" /> Check delivery
      </h2>
      <form onSubmit={submit} className="flex gap-2">
        <label htmlFor={inputId} className="sr-only">
          Pincode
        </label>
        <input
          id={inputId}
          inputMode="numeric"
          autoComplete="postal-code"
          maxLength={6}
          placeholder="Enter pincode"
          value={pincode}
          onChange={(e) => setPincode(e.target.value.replace(/\D/g, ""))}
          aria-invalid={error ? true : undefined}
          aria-describedby={`${inputId}-result`}
          className="h-11 min-w-0 flex-1 border border-grey-200 px-3 text-sm focus:border-ink"
        />
        <button type="submit" disabled={busy} className="h-11 border border-ink px-4 text-sm font-semibold uppercase disabled:opacity-50">
          {busy ? "Checking…" : "Check"}
        </button>
      </form>
      <div id={`${inputId}-result`} aria-live="polite" className="mt-3 text-sm">
        {error && <p className="text-sale">{error}</p>}
        {result && result.serviceable && result.etaFrom && result.etaTo && (
          <ul className="flex flex-col gap-1">
            <li>
              Delivery by <strong>{formatDeliveryRange(result.etaFrom, result.etaTo)}</strong>
              {result.city ? ` to ${result.city}` : ""}
              {result.state ? `, ${result.state}` : ""}
            </li>
            <li className={result.cod ? "text-success" : "text-grey-500"}>{result.cod ? "Cash on delivery available" : "Cash on delivery not available here; pay online"}</li>
          </ul>
        )}
        {result && !result.serviceable && <p>Sorry, we do not deliver to {result.pincode} yet.</p>}
      </div>
    </section>
  );
}
