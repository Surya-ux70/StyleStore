import { describe, expect, it } from "vitest";
import { isActive, NAV_ITEMS, visibleNav } from "./adminNav";

const labels = (permissions: string[], shipped?: number) => visibleNav(permissions, shipped).map((i) => i.label);

describe("visibleNav", () => {
  it("shows a merchandiser the catalog and content pages that exist now", () => {
    expect(labels(["catalog.write", "media.write", "inventory.write", "content.write"])).toEqual([
      "Dashboard",
      "Products",
      "Media",
      "Inventory",
      "Collections",
      "Homepage",
    ]);
  });

  it("hides pages of later milestones even from the owner, and shows them once shipped", () => {
    const all = NAV_ITEMS.map((i) => i.permission).filter((p): p is string => p !== null);
    expect(labels(all)).toEqual(["Dashboard", "Products", "Media", "Inventory", "Collections", "Homepage", "Coupons", "Settings", "Admin users", "Audit log"]);
    expect(labels(all, 7)).toContain("Orders");
    expect(labels(all, 7)).toContain("Looks");
  });

  it("gives support only the dashboard until orders and customers ship", () => {
    expect(labels(["orders.read", "orders.notes", "returns.create", "customers.read"])).toEqual(["Dashboard"]);
    expect(labels(["orders.read", "orders.notes", "returns.create", "customers.read"], 6)).toEqual(["Dashboard", "Orders", "Customers"]);
  });
});

describe("isActive", () => {
  const products = NAV_ITEMS.find((i) => i.href === "/admin/products")!;
  const dashboard = NAV_ITEMS[0];

  it("marks a section for its sub-pages but the dashboard only on itself", () => {
    expect(isActive(products, "/admin/products/123")).toBe(true);
    expect(isActive(products, "/admin/products-old")).toBe(false);
    expect(isActive(dashboard, "/admin")).toBe(true);
    expect(isActive(dashboard, "/admin/products")).toBe(false);
  });
});
