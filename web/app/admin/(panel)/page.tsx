import { Suspense } from "react";
import { Dashboard } from "@/components/admin/Dashboard";
import { Loading } from "@/components/admin/ui/States";

export default function AdminDashboardPage() {
  return (
    <Suspense fallback={<Loading />}>
      <Dashboard />
    </Suspense>
  );
}
