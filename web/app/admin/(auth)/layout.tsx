export default function AdminAuthLayout({ children }: { children: React.ReactNode }) {
  return <main className="mx-auto flex w-full max-w-md flex-1 flex-col px-4 py-10">{children}</main>;
}
