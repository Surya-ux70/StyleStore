import { Suspense } from "react";
import { AdminHome } from "@/components/admin/AdminHome";

export default function AdminPage() {
  return (
    <Suspense fallback={<p className="text-sm text-muted">Loading…</p>}>
      <AdminHome />
    </Suspense>
  );
}
