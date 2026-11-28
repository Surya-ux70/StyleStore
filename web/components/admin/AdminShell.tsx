"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { createContext, Suspense, useContext, useEffect, useMemo, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { isActive, visibleNav } from "@/lib/adminNav";
import { ConfirmProvider } from "./ui/ConfirmDialog";
import { Loading } from "./ui/States";
import { ToastProvider } from "./ui/Toasts";

export type AdminMe = { id: string; email: string; role: string; permissions: string[] };

type AdminContextValue = { me: AdminMe; can: (permission: string) => boolean };

const AdminContext = createContext<AdminContextValue | null>(null);

/** The signed-in admin and what their role allows. */
export function useAdmin(): AdminContextValue {
  const value = useContext(AdminContext);
  if (!value) {
    throw new Error("useAdmin is only available inside the admin shell.");
  }

  return value;
}

/**
 * The admin panel around every signed-in page (build plan 7.1): sidebar with the items the role may use, top bar with product
 * search and the user menu, toasts and confirm dialogs. Without an admin session it sends the browser to sign-in.
 */
export function AdminShell({ children }: { children: React.ReactNode }) {
  const router = useRouter();
  const [me, setMe] = useState<AdminMe | null>(null);
  const [menuOpen, setMenuOpen] = useState(false);

  useEffect(() => {
    let active = true;
    api<AdminMe>("/api/v1/admin/auth/me")
      .then((result) => active && setMe(result))
      .catch(() => active && router.replace("/admin/login"));
    return () => {
      active = false;
    };
  }, [router]);

  const value = useMemo<AdminContextValue | null>(() => (me ? { me, can: (permission) => me.permissions.includes(permission) } : null), [me]);

  if (!value) {
    return (
      <main className="mx-auto w-full max-w-md px-4 py-10">
        <Loading />
      </main>
    );
  }

  return (
    <AdminContext.Provider value={value}>
      <ToastProvider>
        <ConfirmProvider>
          <div className="flex min-h-screen w-full">
            <aside
              id="admin-sidebar"
              className={`${menuOpen ? "block" : "hidden"} fixed inset-y-0 left-0 z-40 w-60 border-r border-line bg-background md:static md:block`}
            >
              <div className="px-5 py-5 text-lg font-bold tracking-tight">StyleStore admin</div>
              <Suspense fallback={null}>
                <Sidebar permissions={value.me.permissions} onNavigate={() => setMenuOpen(false)} />
              </Suspense>
            </aside>
            <div className="flex min-w-0 flex-1 flex-col">
              <TopBar menuOpen={menuOpen} onMenu={() => setMenuOpen((open) => !open)} />
              <main className="flex-1 px-4 py-6 md:px-8">{children}</main>
            </div>
          </div>
        </ConfirmProvider>
      </ToastProvider>
    </AdminContext.Provider>
  );
}

function Sidebar({ permissions, onNavigate }: { permissions: string[]; onNavigate: () => void }) {
  const pathname = usePathname();
  return (
    <nav aria-label="Admin">
      <ul className="flex flex-col gap-0.5 px-3 pb-6">
        {visibleNav(permissions).map((item) => {
          const active = isActive(item, pathname);
          return (
            <li key={item.href}>
              <Link
                href={item.href}
                onClick={onNavigate}
                aria-current={active ? "page" : undefined}
                className={`block rounded-md px-3 py-2 text-sm ${active ? "bg-foreground font-semibold text-white" : "hover:bg-neutral-100"}`}
              >
                {item.label}
              </Link>
            </li>
          );
        })}
      </ul>
    </nav>
  );
}

function TopBar({ menuOpen, onMenu }: { menuOpen: boolean; onMenu: () => void }) {
  const router = useRouter();
  const { me, can } = useAdmin();
  const [query, setQuery] = useState("");
  const [userMenu, setUserMenu] = useState(false);

  const search = (event: FormEvent) => {
    event.preventDefault();
    const q = query.trim();
    router.push(q ? `/admin/products?q=${encodeURIComponent(q)}` : "/admin/products");
  };

  return (
    <header className="sticky top-0 z-30 flex items-center gap-3 border-b border-line bg-background px-4 py-3 md:px-8">
      <button
        type="button"
        className="rounded-md border border-line px-3 py-1 text-sm md:hidden"
        aria-controls="admin-sidebar"
        aria-expanded={menuOpen}
        onClick={onMenu}
      >
        Menu
      </button>
      {can("catalog.write") && (
        <form role="search" onSubmit={search} className="flex-1">
          <label htmlFor="admin-search" className="sr-only">
            Search products by title or SKU
          </label>
          <input
            id="admin-search"
            type="search"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            placeholder="Search products by title or SKU"
            className="w-full max-w-md rounded-md border border-line px-3 py-2 text-sm"
          />
        </form>
      )}
      <div className="relative ml-auto">
        <button
          type="button"
          aria-haspopup="menu"
          aria-expanded={userMenu}
          className="rounded-md border border-line px-3 py-2 text-sm"
          onClick={() => setUserMenu((open) => !open)}
        >
          {me.email}
        </button>
        {userMenu && (
          <div role="menu" className="absolute right-0 mt-2 w-56 rounded-md border border-line bg-background p-2 shadow-lg">
            <p className="px-2 py-1 text-xs text-muted">Signed in as {me.role}</p>
            <button
              type="button"
              role="menuitem"
              className="w-full rounded px-2 py-2 text-left text-sm hover:bg-neutral-100"
              onClick={async () => {
                await api("/api/v1/admin/auth/logout", { method: "POST" });
                router.replace("/admin/login");
              }}
            >
              Sign out
            </button>
          </div>
        )}
      </div>
    </header>
  );
}
