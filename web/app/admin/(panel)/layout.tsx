import { AdminShell } from "@/components/admin/AdminShell";

/** Every signed-in admin page: sidebar (by role), top bar, toasts and confirm dialogs. */
export default function AdminPanelLayout({ children }: { children: React.ReactNode }) {
  return <AdminShell>{children}</AdminShell>;
}
