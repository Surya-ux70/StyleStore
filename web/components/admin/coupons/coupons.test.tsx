import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { AdminShell } from "../AdminShell";
import { couponBody, CouponsPage, rupeesToMinor, type AdminCoupon } from "./CouponsPage";

vi.mock("next/navigation", () => ({ useRouter: () => ({ replace: vi.fn(), push: vi.fn() }), usePathname: () => "/admin/coupons", useSearchParams: () => new URLSearchParams() }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const owner = { id: "u1", email: "owner@example.com", role: "Owner", permissions: ["commerce.write"] };
const coupon = (code: string, extra: Partial<AdminCoupon> = {}): AdminCoupon => ({
  code,
  kind: "percent",
  value: 10,
  buy: null,
  get: null,
  description: "10% off",
  minCartMinor: null,
  maxDiscountMinor: null,
  startsAt: null,
  endsAt: null,
  usageLimit: 100,
  perCustomerLimit: null,
  usedCount: 3,
  isActive: true,
  status: "active",
  createdAt: "2026-11-30T00:00:00Z",
  ...extra,
});

describe("coupon form helpers", () => {
  it("turns rupees into paise and empty fields into null", () => {
    expect(rupeesToMinor("1,499")).toBe(149900);
    expect(rupeesToMinor("₹ 99.50")).toBe(9950);
    expect(rupeesToMinor(" ")).toBeNull();
  });

  it("sends flat amounts in paise, percent as a number, and buy x get y quantities only for that type", () => {
    const base = { code: " save200 ", kind: "flat", value: "200", buy: "2", get: "1", minCart: "999", maxDiscount: "50", startsAt: "", endsAt: "", usageLimit: "", perCustomerLimit: "1" };
    expect(couponBody(base)).toEqual({ code: "save200", kind: "flat", value: 20000, buy: null, get: null, minCartMinor: 99900, maxDiscountMinor: null, startsAt: null, endsAt: null, usageLimit: null, perCustomerLimit: 1 });
    expect(couponBody({ ...base, kind: "bxgy", value: "100" })).toMatchObject({ value: 100, buy: 2, get: 1 });
    expect(couponBody({ ...base, kind: "percent", value: "15" })).toMatchObject({ value: 15, maxDiscountMinor: 5000 });
  });
});

describe("coupons page", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("lists coupons, creates one, pauses with confirmation and shows the usage report", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/auth/me") return json(owner);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/coupons" && init?.method === "GET") return json({ items: [coupon("SAVE10")] });
      if (url === "/api/v1/admin/coupons") return json(coupon("FLAT200", { kind: "flat", value: 20000, description: "₹200 off", usedCount: 0 }), 201);
      if (url === "/api/v1/admin/coupons/SAVE10") return json(coupon("SAVE10", { isActive: false, status: "paused" }));
      if (url === "/api/v1/admin/coupons/SAVE10/usage")
        return json({ code: "SAVE10", usedCount: 3, discountTotalMinor: 45000, orders: [{ orderId: "o1", orderNumber: "SS-000123", customerId: "c1", discountMinor: 15000, redeemedAt: "2026-11-30T10:00:00Z" }] });
      throw new Error(url);
    });
    render(
      <AdminShell>
        <CouponsPage />
      </AdminShell>,
    );

    const row = await screen.findByRole("row", { name: /SAVE10/ });
    expect(within(row).getByText("3 / 100")).toBeInTheDocument();
    expect(within(row).getByText("Active")).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Code"), "FLAT200");
    await userEvent.selectOptions(screen.getByLabelText("Type"), "flat");
    await userEvent.type(screen.getByLabelText("Amount off (₹)"), "200");
    await userEvent.click(screen.getByRole("button", { name: "Create coupon" }));
    expect(await screen.findByRole("row", { name: /FLAT200/ })).toBeInTheDocument();
    const sent = JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/coupons" && i?.method === "POST")![1].body);
    expect(sent).toMatchObject({ code: "FLAT200", kind: "flat", value: 20000 });

    await userEvent.click(within(screen.getByRole("row", { name: /SAVE10/ })).getByRole("button", { name: "Pause" }));
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Pause" }));
    await waitFor(() => expect(within(screen.getByRole("row", { name: /SAVE10/ })).getByText("Paused")).toBeInTheDocument());
    expect(within(screen.getByRole("row", { name: /SAVE10/ })).getByRole("button", { name: "Resume" })).toBeInTheDocument();

    await userEvent.click(within(screen.getByRole("row", { name: /SAVE10/ })).getByRole("button", { name: "Usage" }));
    const dialog = await screen.findByRole("dialog", { name: "SAVE10 usage" });
    expect(within(dialog).getByText(/Used 3 times, ₹450 given in discounts/)).toBeInTheDocument();
    expect(within(dialog).getByText("SS-000123")).toBeInTheDocument();
  });

  it("shows field errors from the API next to the fields", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/auth/me") return json(owner);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/coupons" && init?.method === "GET") return json({ items: [] });
      if (url === "/api/v1/admin/coupons") return json({ title: "The request is not valid", status: 400, code: "VALIDATION_FAILED", errors: { code: ["A coupon with this code already exists."] } }, 400);
      throw new Error(url);
    });
    render(
      <AdminShell>
        <CouponsPage />
      </AdminShell>,
    );

    expect(await screen.findByText("No coupons yet")).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("Code"), "SAVE10");
    await userEvent.type(screen.getByLabelText("Percent off"), "10");
    await userEvent.click(screen.getByRole("button", { name: "Create coupon" }));
    expect(await screen.findByText("A coupon with this code already exists.")).toBeInTheDocument();
  });
});
