import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import type { AdminCategory } from "@/lib/admin/types";
import { ConfirmProvider } from "../ui/ConfirmDialog";
import { ToastProvider } from "../ui/Toasts";
import { CategoryTree } from "./CategoryTree";
import { collectionBody, CollectionsTab } from "./CollectionsTab";
import { BrandsTab, chartBody, chartDraft, typeBody, typeDraft } from "./ReferenceTabs";

vi.mock("next/navigation", () => ({ useRouter: () => ({ replace: vi.fn() }), usePathname: () => "/admin/collections", useSearchParams: () => new URLSearchParams() }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const renderAdmin = (ui: ReactElement) =>
  render(
    <ToastProvider>
      <ConfirmProvider>{ui}</ConfirmProvider>
    </ToastProvider>,
  );

const cat = (id: string, name: string, children: AdminCategory[] = [], parentId: string | null = null): AdminCategory => ({ id, parentId, slug: id, name, imageKey: null, sortOrder: 0, productCount: 0, children });

describe("catalog structure", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("reorders the category tree with the arrow buttons and saves it whole", async () => {
    const tree = [cat("top", "Topwear", [cat("shirts", "Shirts", [], "top")]), cat("bottoms", "Bottoms")];
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/admin/categories") return json(tree);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/categories/tree") return json([cat("bottoms", "Bottoms", [cat("shirts", "Shirts", [], "bottoms")]), cat("top", "Topwear")]);
      throw new Error(url);
    });
    renderAdmin(<CategoryTree />);

    await screen.findByRole("list", { name: "Category tree" });
    expect(screen.getByRole("button", { name: "Move Topwear out a level" })).toBeDisabled();
    await userEvent.click(screen.getByRole("button", { name: "Move Bottoms up" }));
    await userEvent.click(screen.getByRole("button", { name: "Move Shirts out a level" }));
    await userEvent.click(screen.getByRole("button", { name: "Move Shirts up" }));
    expect(screen.getByText("The order has changed.")).toBeInTheDocument(); // (dnd-kit has its own status region for announcements)
    await userEvent.click(screen.getByRole("button", { name: "Save order" }));

    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === "/api/v1/admin/categories/tree")).toBe(true));
    const body = JSON.parse(fetchMock.mock.calls.find(([u]) => u === "/api/v1/admin/categories/tree")![1].body);
    expect(body.nodes).toEqual([
      { id: "bottoms", parentId: null },
      { id: "shirts", parentId: null },
      { id: "top", parentId: null },
    ]);
    await waitFor(() => expect(screen.queryByText("The order has changed.")).not.toBeInTheDocument());
    expect(await screen.findByText("Category order saved.")).toBeInTheDocument();
  });

  it("explains why a category cannot be deleted", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/categories") return json([cat("shirts", "Shirts")]);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (init?.method === "DELETE") return json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { category: ["4 products are in this category. Move them to another category first."] } }, 400);
      throw new Error(url);
    });
    renderAdmin(<CategoryTree />);
    await userEvent.click(await screen.findByRole("button", { name: "Delete" }));
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Delete" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("4 products are in this category");
  });

  it("makes a hand-picked collection from product search, in order", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/admin/collections") return json([]);
      if (url === "/api/v1/admin/categories") return json([]);
      if (url.startsWith("/api/v1/admin/products?q=oxford")) return json({ items: [{ id: "p1", slug: "oxford", title: "Oxford Shirt", status: "active" }, { id: "p2", slug: "oxford-2", title: "Oxford Shirt II", status: "draft" }], nextCursor: null, total: 2 });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      return json({ id: "c1" }, 201);
    });
    renderAdmin(<CollectionsTab />);

    await userEvent.click(await screen.findByRole("button", { name: "New collection" }));
    await userEvent.type(screen.getByLabelText("Title"), "Editors' pick");
    await userEvent.type(screen.getByLabelText("Find products"), "oxford{Enter}");
    const results = await screen.findAllByRole("button", { name: "Add" });
    await userEvent.click(results[1]);
    await userEvent.click(results[0]);
    expect(within(screen.getByRole("list", { name: "Products in order" })).getAllByRole("listitem").map((li) => li.textContent)).toEqual([expect.stringContaining("Oxford Shirt II"), expect.stringContaining("Oxford Shirt")]);
    await userEvent.click(screen.getByRole("button", { name: "Save collection" }));

    await waitFor(() => expect(fetchMock.mock.calls.some(([u, i]) => u === "/api/v1/admin/collections" && i?.method === "POST")).toBe(true));
    const post = fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/collections" && i?.method === "POST")!;
    expect(JSON.parse(post[1].body)).toEqual({ title: "Editors' pick", slug: null, isManual: true, productIds: ["p2", "p1"] });
  });

  it("turns rule fields into the API's rules", () => {
    expect(collectionBody({ title: " Linen ", slug: "", isManual: false, products: [], tags: "linen, summer ,", categoryIds: ["c1"], minPrice: "999", maxPrice: "1,999.50", newWithinDays: "30" })).toEqual({
      title: "Linen",
      slug: null,
      isManual: false,
      rules: { tags: ["linen", "summer"], categoryIds: ["c1"], minPriceMinor: 99900, maxPriceMinor: 199950, newWithinDays: 30 },
    });
  });

  it("round-trips size charts and product types through the editors' drafts", () => {
    const chart = { id: "s1", name: "Shirts", measurements: { S: { chest_cm: 96, length_cm: 70 }, M: { chest_cm: 102, length_cm: 72 } }, productCount: 0 };
    expect(chartBody(chartDraft(chart))).toEqual({ name: "Shirts", measurements: chart.measurements });

    const type = { id: "t1", slug: "polo", name: "Polo", attributeSchema: { fields: [{ key: "collar", label: "Collar", type: "select" as const, options: ["Classic", "Tipped"], required: true }] }, sizes: ["S", "M"], requiresSizeChart: true, hsnCode: "6105", sortOrder: 2, productCount: 0 };
    expect(typeBody(typeDraft(type))).toEqual({ slug: "polo", name: "Polo", sizes: ["S", "M"], requiresSizeChart: true, hsnCode: "6105", sortOrder: 2, attributeSchema: type.attributeSchema });
  });

  it("creates a brand and shows the API's field errors", async () => {
    let posts = 0;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/brands" && init?.method === "GET") return json([]);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      posts++;
      return posts === 1 ? json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { slug: ["Another brand already uses \"loom\"."] } }, 400) : json({ id: "b1" }, 201);
    });
    renderAdmin(<BrandsTab />);

    await userEvent.click(await screen.findByRole("button", { name: "New brand" }));
    await userEvent.type(screen.getByLabelText("Name"), "Loom");
    await userEvent.click(screen.getByRole("button", { name: "Save brand" }));
    expect(await screen.findByText('Another brand already uses "loom".')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("Slug"), "loom-co");
    await userEvent.click(screen.getByRole("button", { name: "Save brand" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Save brand" })).not.toBeInTheDocument());
  });
});
