import { Suspense } from "react";
import { HomepagePage } from "@/components/admin/content/HomepagePage";
import { Loading } from "@/components/admin/ui/States";

export default function AdminHomepagePage() {
  return (
    <Suspense fallback={<Loading />}>
      <HomepagePage />
    </Suspense>
  );
}
