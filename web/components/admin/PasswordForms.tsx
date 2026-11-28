"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useState } from "react";
import { ApiError, api } from "@/lib/api";

export const MIN_PASSWORD_LENGTH = 12;

/** The same first checks as the API's password policy, for instant feedback. The API decides. */
export function passwordProblem(password: string, confirm: string): string | null {
  if (password.length < MIN_PASSWORD_LENGTH) {
    return `Use at least ${MIN_PASSWORD_LENGTH} characters.`;
  }

  if (password !== confirm) {
    return "The two passwords do not match.";
  }

  return null;
}

/** "Forgot your password?": always answers the same, whether or not the email is an admin. */
export function ForgotPasswordForm() {
  const [email, setEmail] = useState("");
  const [sent, setSent] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (sent) {
    return (
      <div className="flex flex-col gap-3">
        <h1 className="text-2xl font-bold">Check your email</h1>
        <p className="text-sm text-muted">If {email} belongs to an admin, a link to choose a new password is on its way. It works for 30 minutes.</p>
        <Link href="/admin/login" className="text-sm underline">
          Back to sign-in
        </Link>
      </div>
    );
  }

  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={async (event) => {
        event.preventDefault();
        setBusy(true);
        setError(null);
        try {
          await api("/api/v1/admin/auth/password/forgot", { method: "POST", body: { email } });
          setSent(true);
        } catch (caught) {
          setError(caught instanceof ApiError ? caught.problem.title : "Something went wrong. Try again.");
        } finally {
          setBusy(false);
        }
      }}
    >
      <h1 className="text-2xl font-bold">Forgot your password?</h1>
      <label className="flex flex-col gap-1 text-sm">
        Email
        <input type="email" required autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} className="rounded-md border border-line p-3 text-base" />
      </label>
      {error && (
        <p role="alert" className="text-sm text-sale">
          {error}
        </p>
      )}
      <button type="submit" disabled={busy} className="rounded-md bg-foreground py-3 font-semibold text-background disabled:opacity-60">
        Email me a link
      </button>
    </form>
  );
}

/** Choosing a password from an emailed link: a reset, or accepting an invitation. The token is in the URL. */
export function SetPasswordForm({ mode }: { mode: "reset" | "invite" }) {
  const token = useSearchParams().get("token") ?? "";
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (done) {
    return (
      <div className="flex flex-col gap-3">
        <h1 className="text-2xl font-bold">Password saved</h1>
        <p className="text-sm text-muted">
          {mode === "invite" ? "Sign in now; you will set up two-factor sign-in next." : "Sign in with your new password. Other devices were signed out."}
        </p>
        <Link href="/admin/login" className="rounded-md bg-foreground py-3 text-center font-semibold text-background">
          Sign in
        </Link>
      </div>
    );
  }

  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={async (event) => {
        event.preventDefault();
        const problem = passwordProblem(password, confirm);
        if (problem) {
          setError(problem);
          return;
        }

        setBusy(true);
        setError(null);
        try {
          await api("/api/v1/admin/auth/password/reset", { method: "POST", body: { token, password } });
          setDone(true);
        } catch (caught) {
          setError(caught instanceof ApiError ? (caught.fieldError("token") ?? caught.fieldError("password") ?? caught.problem.title) : "Something went wrong. Try again.");
        } finally {
          setBusy(false);
        }
      }}
    >
      <h1 className="text-2xl font-bold">{mode === "invite" ? "Welcome. Choose your password" : "Choose a new password"}</h1>
      {!token && (
        <p role="alert" className="text-sm text-sale">
          This link is incomplete. Open it again from the email.
        </p>
      )}
      <label className="flex flex-col gap-1 text-sm">
        New password (at least {MIN_PASSWORD_LENGTH} characters)
        <input type="password" required autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} className="rounded-md border border-line p-3 text-base" />
      </label>
      <label className="flex flex-col gap-1 text-sm">
        Repeat it
        <input type="password" required autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} className="rounded-md border border-line p-3 text-base" />
      </label>
      {error && (
        <p role="alert" className="text-sm text-sale">
          {error}
        </p>
      )}
      <button type="submit" disabled={busy || !token} className="rounded-md bg-foreground py-3 font-semibold text-background disabled:opacity-60">
        Save password
      </button>
    </form>
  );
}
