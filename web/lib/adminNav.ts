/**
 * The admin sidebar (build plan 7.1). Each item needs a permission (null: every admin) and appears only once its milestone
 * has shipped, so nobody clicks into a page that does not exist yet.
 */

export type NavItem = {
  href: string;
  label: string;
  permission: string | null;
  /** The milestone that delivers the page (3 = M3). */
  milestone: number;
};

/** The milestone the admin is at; raise it as later milestones ship. */
export const SHIPPED_MILESTONE = 5;

export const NAV_ITEMS: NavItem[] = [
  { href: "/admin", label: "Dashboard", permission: null, milestone: 3 },
  { href: "/admin/products", label: "Products", permission: "catalog.write", milestone: 3 },
  { href: "/admin/media", label: "Media", permission: "media.write", milestone: 3 },
  { href: "/admin/inventory", label: "Inventory", permission: "inventory.write", milestone: 3 },
  { href: "/admin/orders", label: "Orders", permission: "orders.read", milestone: 6 },
  { href: "/admin/returns", label: "Returns", permission: "returns.write", milestone: 6 },
  { href: "/admin/collections", label: "Collections", permission: "catalog.write", milestone: 3 },
  { href: "/admin/homepage", label: "Homepage", permission: "content.write", milestone: 3 },
  { href: "/admin/looks", label: "Looks", permission: "content.write", milestone: 7 },
  { href: "/admin/articles", label: "Articles", permission: "content.write", milestone: 7 },
  { href: "/admin/coupons", label: "Coupons", permission: "commerce.write", milestone: 5 },
  { href: "/admin/reviews", label: "Reviews", permission: "content.write", milestone: 7 },
  { href: "/admin/customers", label: "Customers", permission: "customers.read", milestone: 6 },
  { href: "/admin/settings", label: "Settings", permission: "settings.write", milestone: 5 },
  { href: "/admin/users", label: "Admin users", permission: "admins.manage", milestone: 3 },
  { href: "/admin/audit", label: "Audit log", permission: "audit.read", milestone: 3 },
];

/** The items an admin with these permissions sees now. */
export function visibleNav(permissions: readonly string[], shipped = SHIPPED_MILESTONE): NavItem[] {
  return NAV_ITEMS.filter((item) => item.milestone <= shipped && (item.permission === null || permissions.includes(item.permission)));
}

/** True when the item is the current page (the dashboard only on /admin itself, others for their sub-pages too). */
export function isActive(item: NavItem, pathname: string): boolean {
  return item.href === "/admin" ? pathname === "/admin" : pathname === item.href || pathname.startsWith(`${item.href}/`);
}
