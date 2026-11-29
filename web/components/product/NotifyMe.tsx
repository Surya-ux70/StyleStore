"use client";

import { useId, useState, type FormEvent } from "react";
import { api, ApiError } from "@/lib/api";
import { requestStockAlert } from "@/lib/store/client";
import { useCustomer, type Customer } from "../store/CustomerProvider";
import { LazyLoginSheet } from "../store/LazyLoginSheet";
import { Button } from "../ui/Button";

type Phase = { step: "idle" } | { step: "email" } | { step: "done"; email: string | null } | { step: "error"; message: string };

/**
 * "Notify me" for a sold-out size (POST /account/stock-alerts). Guests sign in first; a shopper without an email on their
 * profile is asked for one, because the alert is emailed when the size comes back.
 */
export function NotifyMe({ variantId, size }: { variantId: string; size: string }) {
  const emailId = useId();
  const { customer, setCustomer } = useCustomer();
  const [phase, setPhase] = useState<Phase>({ step: "idle" });
  const [signingIn, setSigningIn] = useState(false);
  const [email, setEmail] = useState("");
  const [emailError, setEmailError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const subscribe = async (who: Customer | null) => {
    setBusy(true);
    try {
      await requestStockAlert(variantId);
      setPhase({ step: "done", email: who?.email ?? null });
    } catch (error) {
      if (error instanceof ApiError && error.fieldError("email")) {
        setPhase({ step: "email" });
      } else if (error instanceof ApiError && error.fieldError("variantId")) {
        setPhase({ step: "error", message: error.fieldError("variantId")! });
      } else if (error instanceof ApiError && error.status === 404) {
        setPhase({ step: "error", message: "This size is no longer sold." });
      } else {
        setPhase({ step: "error", message: "Could not set the alert. Try again." });
      }
    } finally {
      setBusy(false);
    }
  };

  const start = () => (customer ? subscribe(customer) : setSigningIn(true));

  const saveEmail = async (event: FormEvent) => {
    event.preventDefault();
    setEmailError(null);
    setBusy(true);
    try {
      const updated = await api<Customer>("/api/v1/me", { method: "PATCH", body: { email: email.trim() } });
      setCustomer(updated);
      await subscribe(updated);
    } catch (error) {
      setEmailError(error instanceof ApiError ? (error.fieldError("email") ?? error.message) : "Could not save your email. Try again.");
      setBusy(false);
    }
  };

  if (phase.step === "done") {
    return (
      <p role="status" className="border border-success bg-paper px-4 py-3 text-sm text-success">
        Done. We will email you{phase.email ? ` at ${phase.email}` : ""} when size {size} is back.
      </p>
    );
  }

  if (phase.step === "email") {
    return (
      <form onSubmit={saveEmail} className="flex flex-col gap-2">
        <label htmlFor={emailId} className="text-sm">
          Where should we email you when size {size} is back?
        </label>
        <div className="flex gap-2">
          <input
            id={emailId}
            type="email"
            required
            autoComplete="email"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            aria-invalid={emailError ? true : undefined}
            aria-describedby={emailError ? `${emailId}-error` : undefined}
            className="h-12 min-w-0 flex-1 border border-grey-200 px-3 text-sm focus:border-ink"
          />
          <Button type="submit" size="lg" busy={busy}>
            Notify me
          </Button>
        </div>
        {emailError && (
          <p id={`${emailId}-error`} className="text-sm text-sale">
            {emailError}
          </p>
        )}
      </form>
    );
  }

  return (
    <div className="flex flex-col gap-2">
      <Button size="lg" block onClick={start} busy={busy}>
        Notify me when size {size} is back
      </Button>
      {phase.step === "error" && (
        <p className="text-sm text-sale" role="alert">
          {phase.message}
        </p>
      )}
      <LazyLoginSheet
        open={signingIn}
        title="Sign in to get a back-in-stock alert"
        onClose={() => setSigningIn(false)}
        onSignedIn={(signedIn) => {
          setSigningIn(false);
          setCustomer(signedIn);
          void subscribe(signedIn);
        }}
      />
    </div>
  );
}
