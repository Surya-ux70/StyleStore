import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { addressLine, validateAddress, type Address } from "@/lib/store/addresses";
import { StoreProviders } from "../store/StoreProviders";
import { AddressesPage } from "./AddressesPage";

vi.mock("next/navigation", () => ({ usePathname: () => "/account/addresses", useRouter: () => ({ push: vi.fn(), replace: vi.fn() }) }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const asha = { id: "c1", phone: "+919876543210", name: "Asha", email: null, savedSizes: {} };
const home: Address = { id: "a1", name: "Asha Rao", phone: "9876543210", line1: "12 3rd Cross", line2: null, landmark: null, city: "Bengaluru", stateCode: "KA", state: "Karnataka", pincode: "560038", isDefault: true };

describe("address helpers", () => {
  it("checks the same things the API checks", () => {
    const errors = validateAddress({ name: "A", phone: "12345", line1: "", line2: "", landmark: "", city: "", stateCode: "", pincode: "012345" });
    expect(Object.keys(errors).sort()).toEqual(["city", "line1", "name", "phone", "pincode", "stateCode"]);
    expect(validateAddress({ name: "Asha", phone: "+91 98765 43210", line1: "12 Main Rd", line2: "", landmark: "", city: "Pune", stateCode: "MH", pincode: "411001" })).toEqual({});
  });

  it("writes an address on one line", () => {
    expect(addressLine({ ...home, landmark: "Near the metro" })).toBe("12 3rd Cross, Near the metro, Bengaluru, Karnataka 560038");
  });
});

describe("addresses page", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("adds an address with the city and state filled in from the pincode", async () => {
    const saved: Address[] = [];
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/account/addresses" && init?.method === "GET") return json({ items: saved });
      if (url.startsWith("/api/v1/shipping/serviceability")) return json({ pincode: "411001", serviceable: true, cod: true, etaFrom: null, etaTo: null, city: "Pune", state: "Maharashtra", stateCode: "MH" });
      if (url === "/api/v1/account/addresses" && init?.method === "POST") {
        const body = JSON.parse(String(init.body));
        saved.push({ ...home, id: "a2", ...body, state: "Maharashtra", isDefault: true });
        return json(saved[0], 201);
      }
      throw new Error(url);
    });
    render(
      <StoreProviders>
        <AddressesPage />
      </StoreProviders>,
    );

    await userEvent.click(await screen.findByRole("button", { name: "Add an address" }));
    expect(screen.queryByLabelText("Make this my default address")).not.toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("Full name"), "Asha Rao");
    await userEvent.type(screen.getByLabelText("Mobile number"), "9876543210");
    await userEvent.type(screen.getByLabelText("Pincode"), "411001");
    await waitFor(() => expect(screen.getByLabelText("Town or city")).toHaveValue("Pune"));
    expect(screen.getByLabelText("State")).toHaveValue("MH");
    await userEvent.type(screen.getByLabelText("House number, building and street"), "7 FC Road");
    await userEvent.click(screen.getByRole("button", { name: "Save address" }));

    const item = await screen.findByRole("listitem");
    expect(within(item).getByText(/7 FC Road, Pune, Maharashtra 411001/)).toBeInTheDocument();
    expect(within(item).getByText("Default")).toBeInTheDocument();
    const body = JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/account/addresses" && i?.method === "POST")![1].body);
    expect(body).toMatchObject({ name: "Asha Rao", phone: "9876543210", pincode: "411001", city: "Pune", stateCode: "MH", line1: "7 FC Road" });
  });

  it("shows mistakes before sending and the API's field errors after", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/me") return json(asha);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/account/addresses" && init?.method === "GET") return json({ items: [home] });
      if (url === "/api/v1/account/addresses/a1" && init?.method === "PUT") return json({ code: "VALIDATION_FAILED", title: "Check the address", status: 400, errors: { city: ["Enter the town or city."] } }, 400);
      throw new Error(url);
    });
    render(
      <StoreProviders>
        <AddressesPage />
      </StoreProviders>,
    );

    await userEvent.click(await screen.findByRole("button", { name: "Edit address for Asha Rao" }));
    await userEvent.clear(screen.getByLabelText("Mobile number"));
    await userEvent.type(screen.getByLabelText("Mobile number"), "12345");
    await userEvent.click(screen.getByRole("button", { name: "Save address" }));
    expect(screen.getByText("Enter a 10-digit mobile number.")).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([, i]) => i?.method === "PUT")).toBe(false);

    await userEvent.clear(screen.getByLabelText("Mobile number"));
    await userEvent.type(screen.getByLabelText("Mobile number"), "9876543210");
    await userEvent.click(screen.getByRole("button", { name: "Save address" }));
    expect(await screen.findByText("Enter the town or city.")).toBeInTheDocument();
  });
});
