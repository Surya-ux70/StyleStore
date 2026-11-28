"use client";

import { useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import { api } from "@/lib/api";

export type AdminMe = { id: string; email: string; role: string; permissions: string[] };

/**
 * The signed-in admin's landing page until the admin shell arrives in M3: who is signed in, what their role allows, and a
 * warning when few recovery codes are left. Anyone without an admin session is sent to sign-in.
 */
export function AdminHome() {
  const router = useRouter();
  const recoveryLeft = useSearchParams().get("recoveryCodesLeft");
  const [me, setMe] = useState<AdminMe | null>(null);

  useEffect(() => {
    let active = true;
    api<AdminMe>("/api/v1/admin/auth/me")
      .then((result) => active && setMe(result))
      .catch(() => active && router.replace("/admin/login"));
    return () => {
      active = false;
    };
  }, [router]);

  if (!me) {
    return <p className="text-sm text-muted">Loading…</p>;
  }

  return (
    <div className="flex flex-col gap-4">
      <h1 className="text-2xl font-bold">Admin</h1>
      <p>
        Signed in as <strong>{me.email}</strong> ({me.role}).
      </p>
      {recoveryLeft !== null && Number(recoveryLeft) <= 3 && (
        <p role="alert" className="rounded-md border border-sale p-3 text-sm text-sale">
          You signed in with a recovery code and have {recoveryLeft} left. Ask an owner to reset your two-factor sign-in to get new ones.
        </p>
      )}
      <div>
        <h2 className="mb-1 text-sm font-semibold">Your role can</h2>
        <ul className="flex flex-wrap gap-2 text-xs">
          {me.permissions.map((permission) => (
            <li key={permission} className="rounded border border-line px-2 py-1 font-mono">
              {permission}
            </li>
          ))}
        </ul>
      </div>
      <p className="text-sm text-muted">Products, photos, stock and the rest of the admin arrive in milestone M3.</p>
      <button
        type="button"
        className="self-start rounded-md border border-line px-4 py-2 text-sm font-semibold"
        onClick={async () => {
          await api("/api/v1/admin/auth/logout", { method: "POST" });
          router.replace("/admin/login");
        }}
      >
        Sign out
      </button>
    </div>
  );
}
