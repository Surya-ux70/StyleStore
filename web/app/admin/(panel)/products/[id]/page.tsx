import { Suspense } from "react";
import { ProductEditor } from "@/components/admin/products/ProductEditor";
import { Loading } from "@/components/admin/ui/States";

type Params = Promise<{ id: string }>;

/** The id is only known at request time, so it is read inside Suspense (cacheComponents). */
export default function ProductPage({ params }: { params: Params }) {
  return (
    <Suspense fallback={<Loading />}>
      <Editor params={params} />
    </Suspense>
  );
}

async function Editor({ params }: { params: Params }) {
  const { id } = await params;
  return <ProductEditor id={id} />;
}
