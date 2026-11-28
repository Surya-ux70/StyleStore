import { Suspense } from "react";
import { InventoryPage } from "@/components/admin/inventory/InventoryPage";
import { Loading } from "@/components/admin/ui/States";

export default function AdminInventoryPage() {
  return (
    <Suspense fallback={<Loading />}>
      <InventoryPage />
    </Suspense>
  );
}
