"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import QRCode from "qrcode";
import { useEffect, useState } from "react";
import { OtpInput } from "@/components/store/OtpInput";
import { ApiError, api, waitText } from "@/lib/api";
import { isComplete } from "@/lib/otp";

type Setup = { otpauthUri: string; secret: string; recoveryCodes: string[] };

/** Plain-language message for each stable error code of the admin sign-in API. */
export function adminSignInMessage(error: unknown): string {
  if (!(error instanceof ApiError)) {
    return "Something went wrong. Check your connection and try again.";
  }

  switch (error.code) {
    case "UNAUTHENTICATED":
      return error.problem.title;
    case "ACCOUNT_LOCKED":
      return `Too many failed attempts. Try again ${waitText(error.problem.retryAfterSeconds)}.`;
    case "RATE_LIMITED":
      return `Too many attempts from here. Try again ${waitText(error.problem.retryAfterSeconds)}.`;
    case "OTP_INVALID":
      return error.problem.attemptsLeft
        ? `That code is not right. ${error.problem.attemptsLeft} ${error.problem.attemptsLeft === 1 ? "attempt" : "attempts"} left before the account locks.`
        : "That code is not right.";
    case "VALIDATION_FAILED":
      return Object.values(error.problem.errors ?? {})[0]?.[0] ?? error.problem.title;
    default:
      return error.problem.title;
  }
}

/** "JBSWY3DPEHPK3PXP" → "JBSW Y3DP EHPK 3PXP": easier to type into an authenticator by hand. */
export function groupSecret(secret: string): string {
  return secret.replace(/(.{4})/g, "$1 ").trim();
}

/**
 * Admin sign-in in three steps: email and password; then, the first time, setting up an authenticator app (QR code, manual
 * key, ten recovery codes to save, first code to confirm); otherwise a code from the app or a recovery code.
 */
export function AdminLogin() {
  const router = useRouter();
  const [step, setStep] = useState<"password" | "setup" | "code">("password");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [challengeId, setChallengeId] = useState<string | null>(null);
  const [setup, setSetup] = useState<Setup | null>(null);
  const [qr, setQr] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [code, setCode] = useState("");
  const [useRecovery, setUseRecovery] = useState(false);
  const [recovery, setRecovery] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!setup) {
      return;
    }

    let active = true;
    QRCode.toDataURL(setup.otpauthUri, { margin: 1, width: 220 }).then((url) => active && setQr(url));
    return () => {
      active = false;
    };
  }, [setup]);

  function restart(message: string) {
    setStep("password");
    setChallengeId(null);
    setSetup(null);
    setQr(null);
    setCode("");
    setError(message);
  }

  async function login(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ challengeId: string; needsTotpSetup: boolean }>("/api/v1/admin/auth/login", {
        method: "POST",
        body: { email, password },
      });
      setChallengeId(result.challengeId);
      setPassword("");
      if (result.needsTotpSetup) {
        setSetup(await api<Setup>("/api/v1/admin/auth/totp/setup", { method: "POST", body: { challengeId: result.challengeId } }));
        setStep("setup");
      } else {
        setStep("code");
      }
    } catch (caught) {
      setError(adminSignInMessage(caught));
    } finally {
      setBusy(false);
    }
  }

  async function finish(path: "confirm" | "verify", value: string) {
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ recoveryCodesLeft: number | null }>(`/api/v1/admin/auth/totp/${path}`, {
        method: "POST",
        body: { challengeId, code: value },
      });
      router.replace(result.recoveryCodesLeft !== null && result.recoveryCodesLeft !== undefined ? `/admin?recoveryCodesLeft=${result.recoveryCodesLeft}` : "/admin");
    } catch (caught) {
      if (caught instanceof ApiError && (caught.code === "UNAUTHENTICATED" || caught.code === "ACCOUNT_LOCKED")) {
        restart(adminSignInMessage(caught));
      } else {
        setError(adminSignInMessage(caught));
        setCode("");
      }
    } finally {
      setBusy(false);
    }
  }

  function downloadCodes() {
    if (!setup) {
      return;
    }

    const text = `StyleStore admin recovery codes for ${email}\nEach code works once. Keep them somewhere safe.\n\n${setup.recoveryCodes.join("\n")}\n`;
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
    link.download = "stylestore-recovery-codes.txt";
    link.click();
    URL.revokeObjectURL(link.href);
  }

  const alert = error && (
    <p role="alert" className="text-sm text-sale">
      {error}
    </p>
  );

  if (step === "password") {
    return (
      <form onSubmit={login} className="flex flex-col gap-4">
        <h1 className="text-2xl font-bold">Admin sign-in</h1>
        <label className="flex flex-col gap-1 text-sm">
          Email
          <input type="email" required autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} className="rounded-md border border-line p-3 text-base" />
        </label>
        <label className="flex flex-col gap-1 text-sm">
          Password
          <input type="password" required autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} className="rounded-md border border-line p-3 text-base" />
        </label>
        {alert}
        <button type="submit" disabled={busy} className="rounded-md bg-foreground py-3 font-semibold text-background disabled:opacity-60">
          {busy ? "Checking…" : "Continue"}
        </button>
        <Link href="/admin/forgot-password" className="text-sm underline">
          Forgot your password?
        </Link>
      </form>
    );
  }

  if (step === "setup" && setup) {
    return (
      <div className="flex flex-col gap-5">
        <h1 className="text-2xl font-bold">Set up two-factor sign-in</h1>
        <ol className="flex list-decimal flex-col gap-5 pl-5 text-sm">
          <li>
            <p className="mb-2">Scan this with an authenticator app (Google Authenticator, Microsoft Authenticator, 1Password…).</p>
            {qr ? (
              // A data: URL generated in the browser; next/image adds nothing for it.
              // eslint-disable-next-line @next/next/no-img-element
              <img src={qr} alt="QR code for your authenticator app" width={220} height={220} className="rounded border border-line" />
            ) : (
              <div className="h-[220px] w-[220px] animate-pulse rounded bg-line" />
            )}
            <p className="mt-2 text-muted">
              Can&apos;t scan? Enter this key: <code className="font-mono text-foreground">{groupSecret(setup.secret)}</code>
            </p>
          </li>
          <li>
            <p className="mb-2">Save these recovery codes. Each one signs you in once if you lose your phone.</p>
            <ul className="grid grid-cols-2 gap-1 rounded border border-line p-3 font-mono" aria-label="Recovery codes">
              {setup.recoveryCodes.map((recoveryCode) => (
                <li key={recoveryCode}>{recoveryCode}</li>
              ))}
            </ul>
            <div className="mt-2 flex gap-3">
              <button type="button" className="underline" onClick={() => void navigator.clipboard?.writeText(setup.recoveryCodes.join("\n"))}>
                Copy
              </button>
              <button type="button" className="underline" onClick={downloadCodes}>
                Download
              </button>
            </div>
            <label className="mt-3 flex items-center gap-2">
              <input type="checkbox" checked={saved} onChange={(e) => setSaved(e.target.checked)} />I have saved my recovery codes
            </label>
          </li>
          <li>
            <p className="mb-2">Enter the 6-digit code the app shows.</p>
            <OtpInput
              value={code}
              disabled={busy || !saved}
              label="Authenticator code"
              onChange={(value) => {
                setCode(value);
                if (isComplete(value)) {
                  void finish("confirm", value);
                }
              }}
            />
          </li>
        </ol>
        {alert}
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-4">
      <h1 className="text-2xl font-bold">Two-factor sign-in</h1>
      {useRecovery ? (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void finish("verify", recovery);
          }}
          className="flex flex-col gap-3"
        >
          <label className="flex flex-col gap-1 text-sm">
            Recovery code
            <input value={recovery} onChange={(e) => setRecovery(e.target.value)} placeholder="xxxxx-xxxxx" autoComplete="off" className="rounded-md border border-line p-3 font-mono text-base" />
          </label>
          <button type="submit" disabled={busy || !recovery.trim()} className="rounded-md bg-foreground py-3 font-semibold text-background disabled:opacity-60">
            Sign in
          </button>
        </form>
      ) : (
        <>
          <p className="text-sm text-muted">Enter the 6-digit code from your authenticator app.</p>
          <OtpInput
            value={code}
            disabled={busy}
            autoFocus
            label="Authenticator code"
            onChange={(value) => {
              setCode(value);
              if (isComplete(value)) {
                void finish("verify", value);
              }
            }}
          />
        </>
      )}
      {alert}
      <button type="button" className="self-start text-sm underline" onClick={() => setUseRecovery((on) => !on)}>
        {useRecovery ? "Use the authenticator app instead" : "Lost your phone? Use a recovery code"}
      </button>
    </div>
  );
}
