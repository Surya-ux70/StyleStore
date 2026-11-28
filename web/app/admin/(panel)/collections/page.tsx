import { Suspense } from "react";
import { CatalogStructurePage } from "@/components/admin/catalog/CatalogStructurePage";
import { Loading } from "@/components/admin/ui/States";

export default function AdminCollectionsPage() {
  return (
    <Suspense fallback={<Loading />}>
      <CatalogStructurePage />
    </Suspense>
  );
}
