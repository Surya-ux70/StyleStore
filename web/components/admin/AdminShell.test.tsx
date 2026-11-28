import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { AdminShell } from "./AdminShell";
import { Dashboard, type DashboardData } from "./Dashboard";

const replace = vi.fn();
const push = vi.fn();
let pathname = "/admin";
let search = new URLSearchParams();
vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace, push }),
  usePathname: () => pathname,
  useSearchParams: () => search,
}));

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

const merchandiser = { id: "a1", email: "merch@example.com", role: "Merchandiser", permissions: ["catalog.write", "media.write", "inventory.write", "content.write"] };

const dashboard: DashboardData = {
  lowStock: { count: 2, items: [{ variantId: "v1", productId: "p1", productTitle: "Oxford Shirt", colour: "Navy", size: "M", sku: "SKU-1", available: 0, threshold: 3 }] },
  failedJobs: null,
  products: { draft: 4, active: 10 },
  photos: { processing: 1, failed: 0 },
  comingSoon: [{ key: "orders_today", title: "Today's orders and revenue", milestone: "M5" }],
};

describe("AdminShell", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    replace.mockReset();
    push.mockReset();
    fetchMock.mockReset();
    pathname = "/admin/products/123";
    search = new URLSearchParams();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("sends anyone without an admin session to sign-in", async () => {
    fetchMock.mockResolvedValueOnce(json({ code: "UNAUTHENTICATED", title: "Sign in" }, 401));
    render(<AdminShell>secret</AdminShell>);
    await waitFor(() => expect(replace).toHaveBeenCalledWith("/admin/login"));
    expect(screen.queryByText("secret")).not.toBeInTheDocument();
  });

  it("shows the role's sidebar with the current section marked, searches products and signs out", async () => {
    fetchMock.mockResolvedValueOnce(json(merchandiser));
    render(<AdminShell>page body</AdminShell>);

    const nav = await screen.findByRole("navigation", { name: "Admin" });
    const links = within(nav).getAllByRole("link").map((l) => l.textContent);
    expect(links).toEqual(["Dashboard", "Products", "Media", "Inventory", "Collections", "Homepage"]);
    expect(within(nav).getByRole("link", { name: "Products" })).toHaveAttribute("aria-current", "page");
    expect(screen.getByText("page body")).toBeInTheDocument();

    await userEvent.type(screen.getByRole("searchbox", { name: /Search products/ }), "oxford{Enter}");
    expect(push).toHaveBeenCalledWith("/admin/products?q=oxford");

    fetchMock.mockResolvedValueOnce(json({ token: "csrf" })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    await userEvent.click(screen.getByRole("button", { name: "merch@example.com" }));
    await userEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    await waitFor(() => expect(replace).toHaveBeenCalledWith("/admin/login"));
  });

  it("hides product search from roles without the catalog", async () => {
    fetchMock.mockResolvedValueOnce(json({ ...merchandiser, role: "Support", permissions: ["orders.read"] }));
    render(<AdminShell>x</AdminShell>);
    await screen.findByRole("navigation", { name: "Admin" });
    expect(screen.queryByRole("searchbox")).not.toBeInTheDocument();
  });
});

describe("Dashboard", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    search = new URLSearchParams();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("shows low stock, counts and the cards that arrive later, without failed jobs for non-owners", async () => {
    fetchMock.mockResolvedValueOnce(json(dashboard));
    render(<Dashboard />);

    const low = await screen.findByRole("region", { name: "Low-stock variants" });
    expect(within(low).getByText("2")).toBeInTheDocument();
    expect(within(low).getByText(/Oxford Shirt · Navy M/)).toBeInTheDocument();
    expect(within(low).getByText("Out")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "Products" })).getByText("10")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "Today's orders and revenue" })).getByText("Arrives in M5.")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Failed jobs" })).not.toBeInTheDocument();
  });

  it("shows failed jobs to owners, warns about recovery codes and retries after an error", async () => {
    search = new URLSearchParams("recoveryCodesLeft=2");
    fetchMock
      .mockResolvedValueOnce(json({ code: "UNKNOWN", title: "Server error" }, 500))
      .mockResolvedValueOnce(json({ ...dashboard, failedJobs: { count: 3, byType: [{ type: "ProcessImage", count: 3 }] } }));
    render(<Dashboard />);

    expect(await screen.findByText("Server error")).toBeInTheDocument();
    expect(screen.getAllByRole("alert")[0]).toHaveTextContent("2 left");
    await userEvent.click(screen.getByRole("button", { name: "Try again" }));
    const failed = await screen.findByRole("region", { name: "Failed jobs" });
    expect(within(failed).getByText("ProcessImage: 3")).toBeInTheDocument();
  });
});
