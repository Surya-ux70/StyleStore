import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { MediaLibrary } from "../media/MediaLibrary";
import { MEDIA_POLL_MS } from "../media/useMediaPoll";
import { ConfirmProvider } from "../ui/ConfirmDialog";
import { ToastProvider } from "../ui/Toasts";
import { InventoryPage, type InventoryRow } from "./InventoryPage";

const replace = vi.fn();
let search = new URLSearchParams();
vi.mock("next/navigation", () => ({ useRouter: () => ({ replace, push: vi.fn(), refresh: vi.fn() }), usePathname: () => "/admin/inventory", useSearchParams: () => search }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const renderAdmin = (ui: ReactElement) =>
  render(
    <ToastProvider>
      <ConfirmProvider>{ui}</ConfirmProvider>
    </ToastProvider>,
  );

const row: InventoryRow = { variantId: "v1", productId: "p1", productTitle: "Oxford Shirt", colour: "Navy", size: "M", sku: "SS-1-NAVY-M", onHand: 5, reserved: 2, available: 3, lowStockThreshold: 3, isActive: true, low: true };

describe("inventory and media pages", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    replace.mockReset();
    fetchMock.mockReset();
    search = new URLSearchParams();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("lists stock, filters to low stock and saves an adjustment with a reason", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.startsWith("/api/v1/admin/inventory?")) return json({ items: [row], nextCursor: null, total: 1 });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/inventory/adjustments") {
        const body = JSON.parse(String(init?.body));
        return body.setOnHand === 1
          ? json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { setOnHand: ["2 are reserved for checkouts and 5 are on hand; the count cannot go below what is reserved or below zero."] } }, 400)
          : json({ ...row, onHand: body.setOnHand, available: body.setOnHand - 2, low: false });
      }
      if (url === "/api/v1/admin/inventory/v1") return json({ ...row, lowStockThreshold: 6 });
      throw new Error(url);
    });
    renderAdmin(<InventoryPage />);

    const line = await screen.findByRole("row", { name: /Oxford Shirt/ });
    expect(within(line).getByText("Low")).toBeInTheDocument();
    await userEvent.click(screen.getByLabelText("Low stock only"));
    expect(replace).toHaveBeenCalledWith("/admin/inventory?lowStock=true");

    await userEvent.click(within(line).getByRole("button", { name: "Adjust SS-1-NAVY-M" }));
    const dialog = screen.getByRole("dialog");
    await userEvent.clear(within(dialog).getByLabelText("New on-hand count"));
    await userEvent.type(within(dialog).getByLabelText("New on-hand count"), "1");
    await userEvent.type(within(dialog).getByLabelText("Reason"), "Recount");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save" }));
    expect(await within(dialog).findByText(/2 are reserved/)).toBeInTheDocument();

    await userEvent.clear(within(dialog).getByLabelText("New on-hand count"));
    await userEvent.type(within(dialog).getByLabelText("New on-hand count"), "12");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    expect(within(screen.getByRole("row", { name: /Oxford Shirt/ })).getByText("12")).toBeInTheDocument();
    const adjustment = fetchMock.mock.calls.filter(([u]) => u === "/api/v1/admin/inventory/adjustments").at(-1)!;
    expect(JSON.parse(adjustment[1].body)).toEqual({ variantId: "v1", setOnHand: 12, reason: "Recount" });

    const threshold = screen.getByLabelText("Low-stock alert for SS-1-NAVY-M");
    await userEvent.clear(threshold);
    await userEvent.type(threshold, "6");
    await userEvent.tab();
    await waitFor(() => expect(fetchMock.mock.calls.some(([u, i]) => u === "/api/v1/admin/inventory/v1" && JSON.parse(i.body).lowStockThreshold === 6)).toBe(true));
  });

  it("checks a stock CSV before importing it", async () => {
    const report = (applied: boolean) => ({ applied, changed: 1, unchanged: 0, errors: 0, lines: [{ line: 2, sku: "SS-1-NAVY-M", before: 5, after: 9, error: null }] });
    fetchMock.mockImplementation(async (url: string) => {
      if (url.startsWith("/api/v1/admin/inventory?")) return json({ items: [row], nextCursor: null, total: 1 });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/inventory/import?dryRun=true") return json(report(false));
      if (url === "/api/v1/admin/inventory/import?dryRun=false") return json(report(true));
      throw new Error(url);
    });
    renderAdmin(<InventoryPage />);
    await screen.findByRole("row", { name: /Oxford Shirt/ });

    await userEvent.click(screen.getByRole("button", { name: "Import CSV" }));
    const dialog = screen.getByRole("dialog", { name: "Import stock counts" });
    await userEvent.upload(within(dialog).getByLabelText("CSV file"), new File(["sku,on_hand\nSS-1-NAVY-M,9\n"], "stock.csv", { type: "text/csv" }));
    await waitFor(() => expect(within(dialog).getByRole("button", { name: "Check file" })).toBeEnabled());
    await userEvent.click(within(dialog).getByRole("button", { name: "Check file" }));
    expect(await within(dialog).findByText("OK")).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole("button", { name: "Import" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    expect(fetchMock.mock.calls.filter(([u]) => String(u).startsWith("/api/v1/admin/inventory?")).length).toBeGreaterThanOrEqual(2); // reloaded
  });

  it("shows the media library by purpose, uploads desktop banners and follows processing", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const banner = { id: "m1", purpose: "banner", productId: null, colourId: null, kind: "packshot", status: "processing", alt: "", sortOrder: 0, variantKeys: {}, width: null, height: null, failureReason: null, fileName: "sale.jpg", crop: "desktop", createdAt: "" };
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/admin/media?purpose=banner&limit=200") return json({ items: [banner] });
      if (url === "/api/v1/admin/media?purpose=article&limit=200") return json({ items: [] });
      if (url === "/api/v1/admin/media?ids=m1") return json({ items: [{ ...banner, status: "ready", variantKeys: { thumb: { webp: "banner/x-thumb.webp" } } }] });
      throw new Error(url);
    });
    renderAdmin(<MediaLibrary />);

    expect(await screen.findByText("sale.jpg")).toBeInTheDocument();
    expect(screen.getByText("Processing")).toBeInTheDocument();
    await act(() => vi.advanceTimersByTimeAsync(MEDIA_POLL_MS));
    await waitFor(() => expect(screen.queryByText("Processing")).not.toBeInTheDocument());
    expect(document.querySelector("img")).toHaveAttribute("src", "/media/banner/x-thumb.webp"); // decorative until it gets alt text

    await userEvent.click(screen.getByRole("tab", { name: "Articles" }));
    expect(await screen.findByText("No photos here yet")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("tab", { name: "Product photos" }));
    expect(screen.getByText(/Colours & photos tab/)).toBeInTheDocument();
  });
});
