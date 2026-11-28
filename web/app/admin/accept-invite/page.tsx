import { Suspense } from "react";
import { SetPasswordForm } from "@/components/admin/PasswordForms";

export const metadata = { title: "Welcome | StyleStore admin" };

export default function AcceptInvitePage() {
  return (
    <Suspense fallback={null}>
      <SetPasswordForm mode="invite" />
    </Suspense>
  );
}
