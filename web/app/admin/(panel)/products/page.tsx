import { Suspense } from "react";
import { ProductList } from "@/components/admin/products/ProductList";
import { Loading } from "@/components/admin/ui/States";

export default function ProductsPage() {
  return (
    <Suspense fallback={<Loading />}>
      <ProductList />
    </Suspense>
  );
}
