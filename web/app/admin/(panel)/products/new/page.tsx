import { Suspense } from "react";
import { ProductEditor } from "@/components/admin/products/ProductEditor";
import { Loading } from "@/components/admin/ui/States";

export default function NewProductPage() {
  return (
    <Suspense fallback={<Loading />}>
      <ProductEditor />
    </Suspense>
  );
}
