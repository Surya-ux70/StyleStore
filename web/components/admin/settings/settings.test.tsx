import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { AdminShell } from "../AdminShell";
import { SettingsPage } from "./SettingsPage";

vi.mock("next/navigation", () => ({ useRouter: () => ({ replace: vi.fn(), push: vi.fn() }), usePathname: () => "/admin/settings", useSearchParams: () => new URLSearchParams() }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const owner = { id: "u1", email: "owner@example.com", role: "Owner", permissions: ["settings.write"] };
const settings = {
  shipping: { freeAboveMinor: 99900, feeMinor: 7900 },
  cod: { enabled: true, maxOrderMinor: 500000, feeMinor: 4900, maxRefusedDeliveries: 2, maxOrdersPerPhonePerDay: 2, confirmAboveMinor: null, confirmFirstOrder: false },
};

describe("settings page", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("shows the saved rules in rupees and saves each form in paise", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/auth/me") return json(owner);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/settings") return json(settings);
      if (url.startsWith("/api/v1/admin/settings/")) return json(JSON.parse(String(init?.body)));
      throw new Error(url);
    });
    render(
      <AdminShell>
        <SettingsPage />
      </AdminShell>,
    );

    const threshold = await screen.findByLabelText("Free delivery from (₹)");
    expect(threshold).toHaveValue("999");
    await userEvent.clear(threshold);
    await userEvent.type(threshold, "1499");
    await userEvent.click(screen.getByRole("button", { name: "Save delivery fee" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/admin/settings/shipping")).toBe(true));
    expect(JSON.parse(fetchMock.mock.calls.find(([u]) => u === "/api/v1/admin/settings/shipping")![1].body)).toEqual({ freeAboveMinor: 149900, feeMinor: 7900 });

    await userEvent.type(screen.getByLabelText("Confirm orders above (₹)"), "3000");
    await userEvent.click(screen.getByLabelText("Confirm every customer's first COD order"));
    await userEvent.click(screen.getByRole("button", { name: "Save COD rules" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/admin/settings/cod")).toBe(true));
    expect(JSON.parse(fetchMock.mock.calls.find(([u]) => u === "/api/v1/admin/settings/cod")![1].body)).toEqual({
      enabled: true,
      maxOrderMinor: 500000,
      feeMinor: 4900,
      maxRefusedDeliveries: 2,
      maxOrdersPerPhonePerDay: 2,
      confirmAboveMinor: 300000,
      confirmFirstOrder: true,
    });
  });
});
