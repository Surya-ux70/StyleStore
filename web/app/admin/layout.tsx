export const metadata = { title: "Admin | StyleStore", robots: { index: false, follow: false } };

export default function AdminLayout({ children }: { children: React.ReactNode }) {
  return <main className="mx-auto flex w-full max-w-md flex-1 flex-col px-4 py-10">{children}</main>;
}
