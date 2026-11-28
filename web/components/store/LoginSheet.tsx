"use client";

import { useEffect, useId, useRef, useState } from "react";
import { ApiError, api, waitText } from "@/lib/api";
import { isComplete } from "@/lib/otp";
import { formatIndianMobile, normaliseIndianMobile } from "@/lib/phone";
import type { Customer } from "./CustomerProvider";
import { OtpInput } from "./OtpInput";

type Props = {
  open: boolean;
  onClose: () => void;
  onSignedIn: (customer: Customer) => void;
  /** Shown above the form, e.g. "Login to continue to checkout". */
  title?: string;
};

/** Plain-language message for each stable error code of the sign-in API. */
export function signInMessage(error: unknown): string {
  if (!(error instanceof ApiError)) {
    return "Something went wrong. Check your connection and try again.";
  }

  switch (error.code) {
    case "VALIDATION_FAILED":
      return error.fieldError("phone") ?? error.fieldError("code") ?? "Please check what you entered.";
    case "OTP_INVALID":
      return error.problem.attemptsLeft
        ? `That code is not right. ${error.problem.attemptsLeft} ${error.problem.attemptsLeft === 1 ? "try" : "tries"} left.`
        : "That code is not right.";
    case "OTP_EXPIRED":
      return "That code has expired. Send a new one.";
    case "OTP_LOCKED":
      return `Too many wrong codes. Try again ${waitText(error.problem.retryAfterSeconds)}.`;
    case "RATE_LIMITED":
      return `Please wait. You can ask for a code again ${waitText(error.problem.retryAfterSeconds)}.`;
    case "SMS_UNAVAILABLE":
      return "We could not send the SMS just now. Please try again.";
    default:
      return error.problem.title;
  }
}

/**
 * The sign-in bottom sheet: mobile number, then the 6-digit code from the SMS. The code is submitted as soon as all six
 * digits are in (typed, pasted or filled by the phone). Resend becomes available after the server's wait time.
 */
export function LoginSheet({ open, onClose, onSignedIn, title = "Sign in or create an account" }: Props) {
  const titleId = useId();
  const phoneId = useId();
  const [step, setStep] = useState<"phone" | "code">("phone");
  const [phone, setPhone] = useState("");
  const [requestId, setRequestId] = useState<string | null>(null);
  const [code, setCode] = useState("");
  const [resendIn, setResendIn] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const submittedCode = useRef<string | null>(null);

  useEffect(() => {
    if (resendIn <= 0) {
      return;
    }

    const timer = setInterval(() => setResendIn((seconds) => Math.max(0, seconds - 1)), 1000);
    return () => clearInterval(timer);
  }, [resendIn]);

  useEffect(() => {
    if (!open) {
      return;
    }

    const onKey = (event: KeyboardEvent) => event.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  async function requestCode() {
    const normalised = normaliseIndianMobile(phone);
    if (!normalised) {
      setError("Enter a valid 10-digit mobile number.");
      return;
    }

    setBusy(true);
    setError(null);
    try {
      const result = await api<{ requestId: string; resendAfterSeconds: number }>("/api/v1/auth/otp/request", {
        method: "POST",
        body: { phone: normalised },
      });
      setRequestId(result.requestId);
      setResendIn(result.resendAfterSeconds);
      setCode("");
      submittedCode.current = null;
      setStep("code");
    } catch (caught) {
      setError(signInMessage(caught));
    } finally {
      setBusy(false);
    }
  }

  async function verify(value: string) {
    if (!requestId || submittedCode.current === value) {
      return;
    }

    submittedCode.current = value;
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ customer: Customer }>("/api/v1/auth/otp/verify", { method: "POST", body: { requestId, code: value } });
      onSignedIn(result.customer);
      setStep("phone");
      setPhone("");
      setCode("");
      onClose();
    } catch (caught) {
      setError(signInMessage(caught));
      setCode("");
      submittedCode.current = null;
    } finally {
      setBusy(false);
    }
  }

  function onCodeChange(value: string) {
    setCode(value);
    if (isComplete(value)) {
      void verify(value);
    }
  }

  if (!open) {
    return null;
  }

  const normalised = normaliseIndianMobile(phone);
  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40 sm:items-center" onClick={onClose}>
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className="w-full max-w-md rounded-t-2xl bg-background p-6 shadow-xl sm:rounded-2xl"
        onClick={(event) => event.stopPropagation()}
      >
        <div className="mb-4 flex items-start justify-between gap-4">
          <h2 id={titleId} className="text-lg font-semibold">
            {step === "phone" ? title : "Enter the code"}
          </h2>
          <button type="button" onClick={onClose} aria-label="Close" className="text-2xl leading-none text-muted">
            ×
          </button>
        </div>

        {step === "phone" ? (
          <form
            onSubmit={(event) => {
              event.preventDefault();
              void requestCode();
            }}
            className="flex flex-col gap-4"
          >
            <div className="flex flex-col gap-1 text-sm">
              <label htmlFor={phoneId}>Mobile number</label>
              <span className="flex items-center rounded-md border border-line focus-within:border-foreground">
                <span className="px-3 text-muted" aria-hidden="true">
                  +91
                </span>
                <input
                  id={phoneId}
                  type="tel"
                  inputMode="numeric"
                  autoComplete="tel-national"
                  autoFocus
                  placeholder="98765 43210"
                  value={phone}
                  onChange={(event) => setPhone(event.target.value)}
                  className="w-full rounded-r-md py-3 pr-3 text-base outline-none"
                />
              </span>
            </div>
            {error && (
              <p role="alert" className="text-sm text-sale">
                {error}
              </p>
            )}
            <button type="submit" disabled={busy} className="rounded-md bg-foreground py-3 font-semibold text-background disabled:opacity-60">
              {busy ? "Sending…" : "Get code"}
            </button>
            <p className="text-xs text-muted">We will send a 6-digit code by SMS. Standard rates may apply.</p>
          </form>
        ) : (
          <div className="flex flex-col gap-4">
            <p className="text-sm text-muted">
              Sent to {normalised ? formatIndianMobile(normalised) : phone}.{" "}
              <button type="button" className="underline" onClick={() => setStep("phone")}>
                Change
              </button>
            </p>
            <OtpInput value={code} onChange={onCodeChange} disabled={busy} autoFocus label="Verification code" />
            {error && (
              <p role="alert" className="text-sm text-sale">
                {error}
              </p>
            )}
            <button
              type="button"
              disabled={resendIn > 0 || busy}
              onClick={() => void requestCode()}
              className="self-start text-sm underline disabled:no-underline disabled:opacity-60"
            >
              {resendIn > 0 ? `Resend code in ${resendIn}s` : "Resend code"}
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
