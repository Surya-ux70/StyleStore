export const metadata = { title: "Admin | StyleStore", robots: { index: false, follow: false } };

export default function AdminHome() {
  return (
    <main className="flex flex-1 flex-col items-center justify-center gap-4 px-6 text-center">
      <h1 className="text-3xl font-bold tracking-tight">Admin</h1>
      <p className="max-w-md text-muted">
        Admin sign-in and the product and photo tools arrive in milestones M2 and M3.
      </p>
    </main>
  );
}
