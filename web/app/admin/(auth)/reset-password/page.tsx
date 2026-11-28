import { Suspense } from "react";
import { SetPasswordForm } from "@/components/admin/PasswordForms";

export const metadata = { title: "New password | StyleStore admin" };

export default function ResetPasswordPage() {
  return (
    <Suspense fallback={null}>
      <SetPasswordForm mode="reset" />
    </Suspense>
  );
}
