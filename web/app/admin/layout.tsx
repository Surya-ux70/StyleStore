export const metadata = { title: "Admin | StyleStore", robots: { index: false, follow: false } };

/** /admin: sign-in pages live in (auth), the signed-in panel with its sidebar in (panel). */
export default function AdminLayout({ children }: { children: React.ReactNode }) {
  return children;
}
