"use client";

import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { useAdmin } from "../AdminShell";
import { Badge, StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, Select, TextInput } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

export type AdminUser = { id: string; email: string; role: string; isActive: boolean; totpEnabled: boolean; invitationPending: boolean; createdAt: string; lastLoginAt: string | null };

export const ROLES = [
  { value: "owner", label: "Owner", note: "Everything, including admin users and settings" },
  { value: "merchandiser", label: "Merchandiser", note: "Products, photos, stock, collections and pages" },
  { value: "fulfilment", label: "Fulfilment", note: "Orders, shipping, returns and stock" },
  { value: "support", label: "Support", note: "Orders and customers, return requests" },
];

/** Admin users (owner only): invite by email, change role, deactivate, and reset two-factor sign-in. */
export function AdminUsersPage() {
  const toast = useToast();
  const confirm = useConfirm();
  const { me } = useAdmin();
  const [users, setUsers] = useState<AdminUser[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [email, setEmail] = useState("");
  const [role, setRole] = useState("merchandiser");
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  useEffect(() => {
    api<{ items: AdminUser[] }>("/api/v1/admin/users").then(({ items }) => setUsers(items), (e: unknown) => setError(firstProblem(e, "Admin users could not be loaded.")));
  }, []);

  if (error) return <ErrorState message={error} />;
  if (!users) return <Loading />;

  const replace = (user: AdminUser) => setUsers((all) => all?.map((u) => (u.id === user.id ? user : u)) ?? null);

  const invite = async (event: FormEvent) => {
    event.preventDefault();
    setErrors({});
    try {
      const created = await api<AdminUser>("/api/v1/admin/users", { method: "POST", body: { email: email.trim(), role } });
      setUsers([...users, created]);
      setEmail("");
      toast.info(`Invitation sent to ${created.email}.`);
    } catch (e) {
      setErrors(fieldErrors(e));
      if (!Object.keys(fieldErrors(e)).length) toast.error(firstProblem(e, "The invitation could not be sent."));
    }
  };

  const act = async (user: AdminUser, label: string, message: string, request: () => Promise<AdminUser>, done: string, danger = false) => {
    if (!(await confirm({ title: `${label}?`, message, confirmLabel: label, danger }))) return;
    try {
      replace(await request());
      toast.info(done);
    } catch (e) {
      toast.error(firstProblem(e, "That did not work."));
    }
  };

  const changeRole = (user: AdminUser, next: string) =>
    act(user, `Make ${user.email} ${ROLES.find((r) => r.value === next)?.label}`, ROLES.find((r) => r.value === next)?.note ?? "", () => api<AdminUser>(`/api/v1/admin/users/${user.id}`, { method: "PATCH", body: { role: next } }), "Role changed.");

  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <h1 className="text-2xl font-bold">Admin users</h1>
      {users.length === 0 ? (
        <EmptyState title="No admins yet" />
      ) : (
        <div className="overflow-x-auto rounded-lg border border-line">
          <table className="w-full text-sm">
            <caption className="sr-only">Admin users</caption>
            <thead className="bg-neutral-50 text-left text-xs uppercase text-muted">
              <tr>
                <th scope="col" className="px-3 py-2">Email</th>
                <th scope="col" className="px-3 py-2">Role</th>
                <th scope="col" className="px-3 py-2">Status</th>
                <th scope="col" className="px-3 py-2">Last sign-in</th>
                <th scope="col" className="px-3 py-2">Actions</th>
              </tr>
            </thead>
            <tbody>
              {users.map((user) => {
                const self = user.id === me.id;
                return (
                  <tr key={user.id} className="border-t border-line">
                    <th scope="row" className="px-3 py-2 text-left font-semibold">
                      {user.email}
                      {self && <span className="ml-2 text-xs font-normal text-muted">(you)</span>}
                    </th>
                    <td className="px-3 py-2">
                      <select aria-label={`Role of ${user.email}`} value={user.role} disabled={self} onChange={(e) => changeRole(user, e.target.value)} className="rounded border border-line bg-background px-2 py-1">
                        {ROLES.map((r) => (
                          <option key={r.value} value={r.value}>
                            {r.label}
                          </option>
                        ))}
                      </select>
                    </td>
                    <td className="px-3 py-2">
                      <span className="flex flex-wrap gap-1">
                        {!user.isActive ? <StatusBadge status="archived" label="Deactivated" /> : user.invitationPending ? <StatusBadge status="queued" label="Invited" /> : <StatusBadge status="active" />}
                        {user.isActive && !user.invitationPending && (user.totpEnabled ? <Badge tone="good">2FA on</Badge> : <Badge tone="warn">2FA not set up</Badge>)}
                      </span>
                    </td>
                    <td className="px-3 py-2 text-muted">{user.lastLoginAt ? new Date(user.lastLoginAt).toLocaleString() : "Never"}</td>
                    <td className="px-3 py-2">
                      {!self && (
                        <span className="flex flex-wrap gap-3">
                          {user.isActive ? (
                            <button type="button" className="text-sale underline" onClick={() => act(user, `Deactivate ${user.email}`, "They are signed out at once and cannot sign in until reactivated.", () => api<AdminUser>(`/api/v1/admin/users/${user.id}`, { method: "PATCH", body: { isActive: false } }), "Deactivated.", true)}>
                              Deactivate
                            </button>
                          ) : (
                            <button type="button" className="underline" onClick={() => act(user, `Reactivate ${user.email}`, "They can sign in again.", () => api<AdminUser>(`/api/v1/admin/users/${user.id}`, { method: "PATCH", body: { isActive: true } }), "Reactivated.")}>
                              Reactivate
                            </button>
                          )}
                          {user.totpEnabled && (
                            <button type="button" className="underline" onClick={() => act(user, `Reset two-factor for ${user.email}`, "They set up a new authenticator at their next sign-in. Use this when a phone is lost.", () => api<AdminUser>(`/api/v1/admin/users/${user.id}/reset-2fa`, { method: "POST" }), "Two-factor reset.", true)}>
                              Reset 2FA
                            </button>
                          )}
                        </span>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      <form onSubmit={invite} className="flex max-w-2xl flex-col gap-3 rounded-lg border border-dashed border-line p-4">
        <h2 className="font-bold">Invite an admin</h2>
        <p className="text-sm text-muted">They get an email with a link to set a password and two-factor sign-in.</p>
        <div className="flex flex-wrap items-end gap-3">
          <div className="min-w-64 flex-1">
            <TextInput label="Email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} error={errors.email?.[0]} />
          </div>
          <div className="w-48">
            <Select label="Role" value={role} onChange={(e) => setRole(e.target.value)} error={errors.role?.[0]} options={ROLES.map((r) => ({ value: r.value, label: r.label }))} hint={ROLES.find((r) => r.value === role)?.note} />
          </div>
          <Button type="submit" variant="primary" disabled={!email.trim()}>
            Send invitation
          </Button>
        </div>
      </form>
    </div>
  );
}
