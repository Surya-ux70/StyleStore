import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { AdminShell } from "../AdminShell";
import { ToastProvider } from "../ui/Toasts";
import { AdminUsersPage, type AdminUser } from "./AdminUsersPage";
import { auditQuery, AuditLogPage, changedFields } from "./AuditLogPage";

vi.mock("next/navigation", () => ({ useRouter: () => ({ replace: vi.fn(), push: vi.fn() }), usePathname: () => "/admin/users", useSearchParams: () => new URLSearchParams() }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const owner = { id: "u1", email: "owner@example.com", role: "Owner", permissions: ["admins.manage", "audit.read"] };
const user = (id: string, email: string, extra: Partial<AdminUser> = {}): AdminUser => ({ id, email, role: "merchandiser", isActive: true, totpEnabled: true, invitationPending: false, createdAt: "", lastLoginAt: null, ...extra });

describe("admin users and audit log", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("lists admins, keeps your own row read-only, invites, changes roles and deactivates with confirmation", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/auth/me") return json(owner);
      if (url === "/api/v1/admin/users" && init?.method === "GET") return json({ items: [user("u1", "owner@example.com", { role: "owner" }), user("u2", "merch@example.com")] });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/users") return json(user("u3", "new@example.com", { role: "support", invitationPending: true, totpEnabled: false }), 201);
      if (url === "/api/v1/admin/users/u2") return json(user("u2", "merch@example.com", JSON.parse(String(init?.body))));
      throw new Error(url);
    });
    render(
      <AdminShell>
        <AdminUsersPage />
      </AdminShell>,
    );

    const mine = await screen.findByRole("row", { name: /owner@example.com/ });
    expect(within(mine).getByLabelText("Role of owner@example.com")).toBeDisabled();
    expect(within(mine).queryByRole("button", { name: "Deactivate" })).not.toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Email"), "new@example.com");
    await userEvent.selectOptions(screen.getByLabelText("Role"), "support");
    await userEvent.click(screen.getByRole("button", { name: "Send invitation" }));
    const invited = await screen.findByRole("row", { name: /new@example.com/ });
    expect(within(invited).getByText("Invited")).toBeInTheDocument();
    expect(JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/users" && i?.method === "POST")![1].body)).toEqual({ email: "new@example.com", role: "support" });

    const merch = screen.getByRole("row", { name: /merch@example.com/ });
    await userEvent.selectOptions(within(merch).getByLabelText("Role of merch@example.com"), "fulfilment");
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: /Make merch@example.com Fulfilment/ }));
    await waitFor(() => expect(within(screen.getByRole("row", { name: /merch@example.com/ })).getByLabelText("Role of merch@example.com")).toHaveValue("fulfilment"));

    await userEvent.click(within(screen.getByRole("row", { name: /merch@example.com/ })).getByRole("button", { name: "Deactivate" }));
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: /Deactivate/ }));
    expect(await within(screen.getByRole("row", { name: /merch@example.com/ })).findByText("Deactivated")).toBeInTheDocument();
    const patches = fetchMock.mock.calls.filter(([u, i]) => u === "/api/v1/admin/users/u2" && i?.method === "PATCH").map(([, i]) => JSON.parse(i.body));
    expect(patches).toEqual([{ role: "fulfilment" }, { isActive: false }]);
  });

  it("builds the audit query with whole days and finds what changed", () => {
    const query = new URLSearchParams(auditQuery({ actor: " owner@example.com ", action: "product.published", entity: "", entityId: "", from: "2026-11-01", to: "2026-11-28" }, 99));
    expect(query.get("actor")).toBe("owner@example.com");
    expect(query.get("action")).toBe("product.published");
    expect(query.has("entity")).toBe(false);
    // Local midnights (independent of daylight-saving changes): from the 1st to the start of the 29th.
    expect([new Date(query.get("from")!).getDate(), new Date(query.get("to")!).getDate(), new Date(query.get("to")!).getHours()]).toEqual([1, 29, 0]);
    expect(query.get("cursor")).toBe("99");
    expect(changedFields({ status: "draft", title: "A" }, { status: "active", title: "A" })).toEqual(["status"]);
    expect(changedFields(null, { name: "X" })).toEqual(["name"]);
  });

  it("shows entries with who did what, opens the details and filters", async () => {
    const entry = { id: 7, actor: "admin:u1", actorEmail: "owner@example.com", action: "product.published", entity: "product", entityId: "p1", before: { status: "draft" }, after: { status: "active" }, createdAt: "2026-11-28T10:00:00Z" };
    fetchMock.mockImplementation(async (url: string) => (String(url).includes("action=stock.adjusted") ? json({ items: [], nextCursor: null }) : json({ items: [entry], nextCursor: "7" })));
    render(
      <ToastProvider>
        <AuditLogPage />
      </ToastProvider>,
    );

    const item = await screen.findByRole("button", { name: /product.published/ });
    expect(item).toHaveTextContent("owner@example.com");
    expect(screen.getByText("Changed: status")).toBeInTheDocument();
    await userEvent.click(item);
    expect(screen.getByText(/"active"/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Load more" })).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Action"), "stock.adjusted");
    await userEvent.click(screen.getByRole("button", { name: "Filter" }));
    expect(await screen.findByText("No entries match")).toBeInTheDocument();
  });
});
