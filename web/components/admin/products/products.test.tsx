import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import type { AdminProduct, AdminProductType } from "@/lib/admin/types";
import { ConfirmProvider } from "../ui/ConfirmDialog";
import { ToastProvider } from "../ui/Toasts";
import { planPhotos } from "./BulkPhotoUpload";
import { ColoursTab, POLL_MS } from "./ColoursTab";
import { DetailsTab } from "./DetailsTab";
import { ProductImport } from "./ProductImport";
import { ProductList } from "./ProductList";
import { PublishTab } from "./PublishTab";
import { buildCells, toMatrix, VariantsTab } from "./VariantsTab";

const replace = vi.fn();
let search = new URLSearchParams();
vi.mock("next/navigation", () => ({ useRouter: () => ({ replace, push: vi.fn() }), usePathname: () => "/admin/products", useSearchParams: () => search }));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const renderAdmin = (ui: ReactElement) =>
  render(
    <ToastProvider>
      <ConfirmProvider>{ui}</ConfirmProvider>
    </ToastProvider>,
  );

const shirt: AdminProductType = {
  id: "t1",
  slug: "shirt",
  name: "Shirt",
  attributeSchema: {
    fields: [
      { key: "fit", label: "Fit", type: "select", options: ["Slim", "Regular"], required: true },
      { key: "care", label: "Care", type: "text", options: [], required: false },
    ],
  },
  sizes: ["S", "M", "L"],
  requiresSizeChart: true,
  hsnCode: "6205",
  sortOrder: 0,
  productCount: 0,
};

const product: AdminProduct = {
  id: "p1",
  slug: "oxford-shirt",
  title: "Oxford Shirt",
  description: "Soft **oxford** cotton",
  productType: "shirt",
  brandId: null,
  categoryIds: [],
  attributes: { fit: "Regular" },
  modelInfo: null,
  sizeChartId: null,
  tags: ["office"],
  seoTitle: null,
  seoDescription: null,
  hsnCode: "6205",
  status: "draft",
  publishedAt: null,
  createdAt: "",
  updatedAt: "",
  colours: [
    { id: "navy", name: "Navy", swatchHex: "#1F2A44", sortOrder: 0 },
    { id: "white", name: "White", swatchHex: "#FFFFFF", sortOrder: 1 },
  ],
  variants: [{ id: "v1", colourId: "navy", size: "M", sizeSort: 1, sku: "SS-1-NAVY-M", barcode: null, priceMinor: 129900, compareAtMinor: null, isActive: true, onHand: 5, reserved: 2, weightGrams: 300 }],
  media: [],
};

const reference = { types: [shirt], categories: [], brands: [], sizeCharts: [{ id: "sc1", name: "Shirts", measurements: {}, productCount: 0 }] };

describe("products admin", () => {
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

  it("lists products, filters through the URL and reports what bulk publishing could not do", async () => {
    search = new URLSearchParams("status=draft");
    fetchMock.mockImplementation(async (url: string) => {
      if (url.startsWith("/api/v1/admin/categories")) return json([]);
      if (url.startsWith("/api/v1/admin/products?")) return json({ items: [{ id: "p1", slug: "oxford-shirt", title: "Oxford Shirt", status: "draft", productType: "shirt", priceFrom: 129900, variantCount: 3, available: 0, thumbnail: null, updatedAt: "" }], nextCursor: null, total: 1 });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/products/bulk-status") return json({ results: [{ id: "p1", ok: false, status: "draft", problems: ["Add at least one colour with a ready photo."] }] });
      throw new Error(url);
    });
    renderAdmin(<ProductList />);

    const row = await screen.findByRole("row", { name: /Oxford Shirt/ });
    expect(within(row).getByText("₹1,299")).toBeInTheDocument();
    expect(within(row).getByText("Out of stock")).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([url]) => url === "/api/v1/admin/products?status=draft")).toBe(true);

    await userEvent.selectOptions(screen.getByLabelText("Stock"), "low");
    expect(replace).toHaveBeenCalledWith("/admin/products?status=draft&stock=low");

    await userEvent.click(screen.getByLabelText("Select row p1"));
    await userEvent.click(within(screen.getByRole("toolbar", { name: "Bulk actions" })).getByRole("button", { name: "Publish" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Oxford Shirt (Add at least one colour with a ready photo.)");
  });

  it("renders the type's attribute form, previews Markdown and sends the details", async () => {
    fetchMock.mockResolvedValueOnce(json({ token: "csrf" })).mockResolvedValueOnce(json({ ...product, id: "p9" }, 201));
    const onSaved = vi.fn();
    renderAdmin(<DetailsTab product={null} reference={reference} onSaved={onSaved} />);

    await userEvent.type(screen.getByLabelText("Title"), "Oxford Shirt");
    await userEvent.type(screen.getByLabelText("Description (Markdown)"), "Soft **oxford**");
    await userEvent.click(screen.getByRole("button", { name: "Preview" }));
    expect(within(screen.getByTestId("description-preview")).getByText("oxford").tagName).toBe("STRONG");
    expect(screen.getByLabelText("Size chart (needed to publish)")).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText("Fit"), "Slim");
    await userEvent.type(screen.getByLabelText("Care (optional)"), "Machine wash");
    await userEvent.type(screen.getByLabelText("Tags (optional)"), "linen, summer ,");
    await userEvent.click(screen.getByRole("button", { name: "Create product" }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(expect.objectContaining({ id: "p9" }), true));
    expect(fetchMock.mock.calls[1][0]).toBe("/api/v1/admin/products");
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toMatchObject({
      title: "Oxford Shirt",
      slug: null,
      description: "Soft **oxford**",
      productType: "shirt",
      attributes: { fit: "Slim", care: "Machine wash" },
      tags: ["linen", "summer"],
      sizeChartId: null,
    });
  });

  it("shows the API's field errors next to the fields", async () => {
    fetchMock.mockResolvedValueOnce(json({ token: "csrf" })).mockResolvedValueOnce(json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { "attributes.fit": ["Choose a fit."] } }, 400));
    renderAdmin(<DetailsTab product={product} reference={reference} onSaved={vi.fn()} />);
    await userEvent.click(screen.getByRole("button", { name: "Save details" }));
    expect(await screen.findByText("Choose a fit.")).toBeInTheDocument();
    expect(screen.getByLabelText("Fit")).toHaveAttribute("aria-invalid", "true");
  });

  it("builds the colour × size matrix from saved variants and turns it into the API's shape", () => {
    const cells = buildCells(product, ["M", "L"]);
    expect(cells.map((c) => `${c.colourId}-${c.size}`)).toEqual(["navy-M", "navy-L", "white-M", "white-L"]);
    expect(cells[0]).toMatchObject({ price: "1299", sku: "SS-1-NAVY-M", onHand: "5", reserved: 2, exists: true });
    expect(cells[1]).toMatchObject({ price: "", sku: "", exists: false });
    expect(toMatrix(cells)).toEqual({ badRow: 1 });
    const priced = cells.map((c) => ({ ...c, price: "1,499.50", compareAt: c.colourId === "navy" ? "1999" : "" }));
    expect(toMatrix(priced)).toMatchObject({ variants: [{ colourId: "navy", size: "M", sku: "SS-1-NAVY-M", priceMinor: 149950, compareAtMinor: 199900, onHand: 5, isActive: true }, { sku: null }, {}, { compareAtMinor: null }] });
  });

  it("applies one price to every row and saves the whole matrix", async () => {
    fetchMock.mockResolvedValueOnce(json({ token: "csrf" })).mockResolvedValueOnce(json(product));
    renderAdmin(<VariantsTab product={product} type={shirt} onChange={vi.fn()} />);

    expect(screen.getByLabelText("M")).toBeChecked(); // the saved size
    expect(screen.getByLabelText("S")).not.toBeChecked();
    await userEvent.click(screen.getByLabelText("L"));
    await userEvent.type(screen.getAllByLabelText("Price (₹)")[0], "999");
    await userEvent.click(screen.getByRole("button", { name: "Apply to all" }));
    expect(screen.getByLabelText("White L price")).toHaveValue("999");
    await userEvent.click(screen.getByRole("button", { name: "Save sizes and prices" }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    const body = JSON.parse(fetchMock.mock.calls[1][1].body);
    expect(body.variants).toHaveLength(4);
    expect(body.variants.every((v: { priceMinor: number }) => v.priceMinor === 99900)).toBe(true);
  });

  it("polls processing photos every 2 seconds and shows them once ready", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const processing = { ...product, media: [{ id: "m1", colourId: "navy", kind: "packshot", status: "processing" as const, alt: "", sortOrder: 0, variantKeys: {}, width: null, height: null, failureReason: null, fileName: "a.jpg" }] };
    fetchMock.mockResolvedValue(json({ items: [{ ...processing.media[0], status: "ready", variantKeys: { thumb: { webp: "p/x-thumb.webp" } } }] }));
    const onChange = vi.fn();
    renderAdmin(<ColoursTab product={processing} onChange={onChange} onRefresh={vi.fn()} />);

    expect(screen.getByText("Processing")).toBeInTheDocument();
    await act(() => vi.advanceTimersByTimeAsync(POLL_MS));
    expect(fetchMock).toHaveBeenCalledWith("/api/v1/admin/media?ids=m1", expect.anything());
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(expect.objectContaining({ media: [expect.objectContaining({ id: "m1", status: "ready" })] })));
  });

  it("lists what blocks publishing", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/preview")) return json({ title: "Oxford Shirt", description: "", priceMinor: 129900, compareAtMinor: null, attributes: {}, modelInfo: null, colours: [], sizes: ["M"], media: [], sizeChart: null, categories: [] });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      return json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { publish: ["Add at least one colour with a ready photo.", "Choose a size chart (shirt products need one)."] } }, 400);
    });
    renderAdmin(<PublishTab product={product} onChange={vi.fn()} />);

    expect(await screen.findByRole("heading", { name: "Oxford Shirt" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Publish" }));
    const alert = await screen.findByRole("alert");
    expect(within(alert).getAllByRole("listitem")).toHaveLength(2);
  });

  it("places bulk photos by product slug and colour, and explains the rest", async () => {
    const load = vi.fn(async (slug: string) => (slug === "oxford-shirt" ? product : null));
    const file = (name: string) => new File(["x"], name, { type: "image/jpeg" });
    const planned = await planPhotos([file("oxford-shirt_navy_2.jpg"), file("oxford-shirt_navy_1.jpg"), file("oxford-shirt_red_1.jpg"), file("missing_navy_1.jpg"), file("DSC001.jpg")], load);

    expect(load).toHaveBeenCalledTimes(2); // each slug once
    const placed = planned.filter((p) => !p.problem);
    expect(placed.map((p) => p.file.name)).toEqual(["oxford-shirt_navy_1.jpg", "oxford-shirt_navy_2.jpg"]);
    expect(planned.find((p) => p.file.name.includes("red"))?.problem).toMatch(/no colour "red" \(Navy, White\)/);
    expect(planned.find((p) => p.file.name.startsWith("missing"))?.problem).toMatch(/No product has the slug "missing"/);
    expect(planned.find((p) => p.file.name === "DSC001.jpg")?.problem).toMatch(/Name it like/);
  });

  it("checks a CSV, shows the rows that need fixing and imports once it is clean", async () => {
    const report = (errors: number, applied = false) => ({ applied, products: 1, variants: 1, errors, productIds: [], lines: [{ line: 2, title: "Tee", colour: "Black", size: "M", sku: null, error: errors ? "Unknown category \"x\"." : null }] });
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json(report(1)))
      .mockResolvedValueOnce(json(report(0)))
      .mockResolvedValueOnce(json(report(0, true)));
    renderAdmin(<ProductImport />);

    const csv = new File(["title,category,colour,size,price,stock\nTee,x,Black,M,999,1\n"], "products.csv", { type: "text/csv" });
    await userEvent.upload(screen.getByLabelText("CSV file"), csv);
    await userEvent.click(screen.getByRole("button", { name: "Check file" }));
    expect(await screen.findByText('Unknown category "x".')).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Import 1 products/ })).not.toBeInTheDocument();
    expect(fetchMock.mock.calls[1][0]).toBe("/api/v1/admin/products/import?dryRun=true");
    expect(fetchMock.mock.calls[1][1].headers["Content-Type"]).toBe("text/csv");
    expect(fetchMock.mock.calls[1][1].body).toContain("Tee,x,Black,M,999,1");

    await userEvent.click(screen.getByRole("button", { name: "Check file" }));
    await userEvent.click(await screen.findByRole("button", { name: "Import 1 products" }));
    expect(await screen.findByRole("link", { name: "See the drafts" })).toBeInTheDocument();
    expect(fetchMock.mock.calls[3][0]).toBe("/api/v1/admin/products/import?dryRun=false");
  });
});
