import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { plainText } from "@/lib/format";
import { EMPTY_CART } from "@/lib/store/cart";
import type { DetailMedia, ProductDetail } from "@/lib/store/types";
import { BagDrawer } from "../bag/BagDrawer";
import { StoreProviders } from "../store/StoreProviders";
import { photosFor } from "./Gallery";
import { PincodeCheck } from "./PincodeCheck";
import { ProductClient } from "./ProductClient";
import { attributeLabel, ProductDetails } from "./ProductDetails";
import { measurementLabel } from "./SizeGuide";
import { ZoomViewer } from "./ZoomViewer";

const push = vi.fn();
vi.mock("next/navigation", () => ({
  usePathname: () => "/products/oxford-shirt",
  useRouter: () => ({ push, replace: vi.fn() }),
}));

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });

const photo = (
  id: string,
  colourId: string | null,
  alt: string,
): DetailMedia => ({
  id,
  colourId,
  kind: "packshot",
  alt,
  width: 1600,
  height: 2000,
  key: `o/${id}`,
  variants: {
    card: { avif: `p/${id}-card.avif`, webp: `p/${id}-card.webp` },
    zoom: { avif: `p/${id}-zoom.avif`, webp: `p/${id}-zoom.webp` },
  },
});

const product: ProductDetail = {
  id: "p1",
  slug: "oxford-shirt",
  title: "Oxford Shirt",
  description: "A **crisp** cotton shirt.",
  productType: "shirt",
  brand: { name: "StyleStore", slug: "stylestore" },
  attributes: {
    fit: "Slim",
    material: "100% cotton",
    wash_care: "Machine wash cold",
    collar: "Button-down",
    occasion: "Work",
  },
  modelInfo: "Model is 6'1\", wears M",
  seoTitle: null,
  seoDescription: null,
  publishedAt: null,
  priceMinor: 129900,
  compareAtMinor: null,
  categories: [{ slug: "shirts", name: "Shirts" }],
  colours: [
    { id: "navy", name: "Navy", swatchHex: "#1f2a44" },
    { id: "white", name: "Off White", swatchHex: "#f8f8f0" },
  ],
  sizes: ["S", "M", "L"],
  variants: [
    { id: "v-navy-s", colourId: "navy", size: "S" },
    { id: "v-navy-m", colourId: "navy", size: "M" },
    { id: "v-navy-l", colourId: "navy", size: "L" },
    { id: "v-white-m", colourId: "white", size: "M" },
  ],
  media: [
    photo("n1", "navy", "Navy front"),
    photo("n2", "navy", "Navy back"),
    photo("w1", "white", "White front"),
    photo("x1", null, "Fabric close-up"),
  ],
  sizeChart: {
    name: "Shirts",
    measurements: {
      S: { chest_cm: 96, length_cm: 70 },
      M: { chest_cm: 101, length_cm: 72 },
      L: { chest_cm: 106, length_cm: 74 },
    },
  },
};

const bagWith = (variantId: string) => ({
  ...EMPTY_CART,
  itemCount: 1,
  canCheckout: true,
  lines: [
    {
      lineId: "l1",
      variantId,
      productId: "p1",
      slug: "oxford-shirt",
      title: "Oxford Shirt",
      colour: "Navy",
      size: "M",
      sku: "OX-N-M",
      quantity: 1,
      unitPriceMinor: 99900,
      compareAtMinor: 129900,
      lineTotalMinor: 99900,
      image: null,
      stock: "low",
      left: 2,
      maxQuantity: 2,
      problem: null,
      sizes: [],
    },
  ],
  totals: {
    ...EMPTY_CART.totals,
    mrpMinor: 129900,
    saleDiscountMinor: 30000,
    subtotalMinor: 99900,
    totalMinor: 99900,
    savingsMinor: 30000,
  },
});

const availability = {
  variants: [
    {
      variantId: "v-navy-s",
      colourId: "navy",
      size: "S",
      priceMinor: 129900,
      compareAtMinor: null,
      stock: "out",
      left: null,
    },
    {
      variantId: "v-navy-m",
      colourId: "navy",
      size: "M",
      priceMinor: 99900,
      compareAtMinor: 129900,
      stock: "low",
      left: 2,
    },
    {
      variantId: "v-navy-l",
      colourId: "navy",
      size: "L",
      priceMinor: 129900,
      compareAtMinor: null,
      stock: "in_stock",
      left: null,
    },
    {
      variantId: "v-white-m",
      colourId: "white",
      size: "M",
      priceMinor: 129900,
      compareAtMinor: null,
      stock: "in_stock",
      left: null,
    },
  ],
};

describe("ProductClient", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    resetCsrfToken();
    push.mockReset();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/catalog/products/p1/availability")
        return json(availability);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/cart/items" && init?.method === "POST")
        return json(bagWith(JSON.parse(String(init.body)).variantId));
      return json({ code: "NOT_FOUND" }, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    window.history.replaceState(null, "", "/products/oxford-shirt");
    Element.prototype.scrollIntoView = vi.fn();
  });

  afterEach(() => vi.unstubAllGlobals());

  const renderPage = () =>
    render(
      <StoreProviders>
        <ProductClient product={product} />
        <BagDrawer />
      </StoreProviders>,
    );

  it("shows the title and static price first, then live stock per size", async () => {
    renderPage();
    expect(
      screen.getByRole("heading", { level: 1, name: "Oxford Shirt" }),
    ).toBeInTheDocument();
    expect(screen.getByText("₹1,299")).toBeInTheDocument();

    expect(
      await screen.findByRole("button", { name: "S sold out" }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "M only 2 left" }),
    ).toBeInTheDocument();
    expect(screen.getByText("23% off")).toBeInTheDocument(); // the colour's cheapest live price
    expect(fetchMock.mock.calls[0][1]).toMatchObject({ cache: "no-store" });
  });

  it("switches the gallery and the URL when another colour is chosen, and reads the colour from a shared link", async () => {
    renderPage();
    expect(screen.getByRole("img", { name: "Navy front" })).toBeInTheDocument();
    expect(
      screen.getByRole("img", { name: "Fabric close-up" }),
    ).toBeInTheDocument(); // shared by all colours

    await userEvent.click(screen.getByRole("button", { name: "Off White" }));
    expect(window.location.search).toBe("?colour=off-white");
    expect(
      screen.getByRole("img", { name: "White front" }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("img", { name: "Navy front" }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("group", { name: /Colour/ })).toHaveTextContent(
      "Off White",
    );
  });

  it("asks for a size before adding, warns about low stock, adds to the bag and opens the drawer", async () => {
    renderPage();
    const [addButton] = screen.getAllByRole("button", { name: "Add to bag" });
    await userEvent.click(addButton);
    expect(screen.getByRole("alert")).toHaveTextContent("Choose a size first.");

    await userEvent.click(
      await screen.findByRole("button", { name: "M only 2 left" }),
    );
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    expect(screen.getByText("Hurry, only 2 left in M.")).toBeInTheDocument();
    await userEvent.click(
      screen.getAllByRole("button", { name: "Add to bag" })[0],
    );
    const drawer = await screen.findByRole("dialog", { name: "Your bag (1)" });
    expect(
      within(drawer).getByRole("link", { name: "Oxford Shirt" }),
    ).toBeInTheDocument();
    expect(
      JSON.parse(
        fetchMock.mock.calls.find(
          ([u, i]) => u === "/api/v1/cart/items" && i?.method === "POST",
        )![1].body,
      ),
    ).toEqual({ variantId: "v-navy-m", quantity: 1 });
    expect(push).not.toHaveBeenCalled();
  });

  it("buy now adds the chosen size and goes straight to checkout without the drawer", async () => {
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "L" }));
    await userEvent.click(
      screen.getAllByRole("button", { name: "Buy now" })[0],
    );
    await waitFor(() => expect(push).toHaveBeenCalledWith("/checkout"));
    expect(
      screen.queryByRole("dialog", { name: /Your bag/ }),
    ).not.toBeInTheDocument();
  });

  it("offers notify me instead of Add to bag for a sold-out size", async () => {
    renderPage();
    await userEvent.click(
      await screen.findByRole("button", { name: "S sold out" }),
    );
    expect(
      screen.getAllByRole("button", { name: "Notify me when size S is back" }),
    ).toHaveLength(2); // desktop and phone bars
    expect(
      screen.queryByRole("button", { name: "Add to bag" }),
    ).not.toBeInTheDocument();
  });

  it("opens the size guide with the chart in size order and the model's size", async () => {
    renderPage();
    await userEvent.click(screen.getByRole("button", { name: "Size guide" }));
    const sheet = screen.getByRole("dialog", { name: "Size guide" });
    const rows = within(sheet).getAllByRole("row");
    expect(rows[0]).toHaveTextContent("SizeChest (cm)Length (cm)");
    expect(rows[2]).toHaveTextContent("M10172");
    expect(within(sheet).getByText(/wears M/)).toBeInTheDocument();
  });

  it("hides the size picker for a one-size product", () => {
    render(
      <StoreProviders>
        <ProductClient
          product={{
            ...product,
            sizes: ["Free"],
            variants: [{ id: "v1", colourId: "navy", size: "Free" }],
            sizeChart: null,
          }}
        />
      </StoreProviders>,
    );
    expect(
      screen.queryByRole("group", { name: "Size" }),
    ).not.toBeInTheDocument();
  });
});

describe("ProductDetails", () => {
  it("groups attributes into fabric and care, fit and details, and renders the description", () => {
    render(
      <ProductDetails
        product={product}
        offers={[{ text: "Flat 10% off on prepaid orders", href: null }]}
      />,
    );
    expect(screen.getByText("crisp").tagName).toBe("STRONG");
    expect(screen.getByText("Machine wash cold")).toBeInTheDocument();
    expect(screen.getByText("Wash care")).toBeInTheDocument();
    expect(screen.getByText("Button-down")).toBeInTheDocument();
    expect(screen.getByText("Occasion")).toBeInTheDocument();
    expect(
      screen.getByText("Flat 10% off on prepaid orders"),
    ).toBeInTheDocument();
  });

  it("labels attributes and measurements readably", () => {
    expect(attributeLabel("wash_care")).toBe("Wash care");
    expect(attributeLabel("washCare")).toBe("Wash care");
    expect(measurementLabel("chest_cm")).toBe("Chest (cm)");
    expect(measurementLabel("waist")).toBe("Waist");
  });
});

describe("helpers", () => {
  it("puts a colour's own photos before shared ones", () => {
    expect(photosFor(product.media, "white").map((m) => m.id)).toEqual([
      "w1",
      "x1",
    ]);
  });

  it("makes a meta description from Markdown", () => {
    expect(
      plainText("## Fit\n\nA **slim** fit. [Size guide](/pages/size)"),
    ).toBe("Fit A slim fit. Size guide");
    expect(plainText("x".repeat(200), 20)).toHaveLength(20);
  });
});

describe("ZoomViewer", () => {
  it("shows the zoom size, moves with the arrow keys and closes on Escape", async () => {
    const onClose = vi.fn();
    render(
      <ZoomViewer media={product.media} startIndex={1} onClose={onClose} />,
    );
    const dialog = screen.getByRole("dialog", { name: "Photo viewer" });
    expect(
      within(dialog).getByRole("img", { name: "Navy back" }),
    ).toHaveAttribute("src", "/media/p/n2-zoom.webp");
    expect(
      screen.getByRole("button", { name: "Close photo viewer" }),
    ).toHaveFocus();

    await userEvent.keyboard("{ArrowRight}");
    expect(
      within(dialog).getByRole("img", { name: "White front" }),
    ).toBeInTheDocument();
    expect(dialog).toHaveTextContent("3 / 4");

    await userEvent.keyboard("{Escape}");
    expect(onClose).toHaveBeenCalled();
  });
});

describe("PincodeCheck", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    window.localStorage.clear();
  });

  afterEach(() => vi.unstubAllGlobals());

  it("checks a pincode and shows delivery dates and COD, then remembers it", async () => {
    fetchMock.mockResolvedValue(
      json({
        pincode: "560001",
        serviceable: true,
        cod: true,
        etaFrom: "2026-12-03",
        etaTo: "2026-12-04",
        city: "Bengaluru",
        state: "Karnataka",
        stateCode: "KA",
      }),
    );
    render(<PincodeCheck />);

    await userEvent.type(screen.getByLabelText("Pincode"), "56a0001");
    await userEvent.click(screen.getByRole("button", { name: "Check" }));

    expect(
      await screen.findByText("Thu, 3 Dec – Fri, 4 Dec"),
    ).toBeInTheDocument();
    expect(screen.getByText(/to Bengaluru, Karnataka/)).toBeInTheDocument();
    expect(screen.getByText("Cash on delivery available")).toBeInTheDocument();
    expect(fetchMock.mock.calls[0][0]).toBe(
      "/api/v1/shipping/serviceability?pincode=560001",
    );
    expect(window.localStorage.getItem("ss_pincode")).toBe("560001");
  });

  it("refuses a short pincode without asking the server and explains places it cannot deliver to", async () => {
    render(<PincodeCheck />);
    await userEvent.type(screen.getByLabelText("Pincode"), "5600");
    await userEvent.click(screen.getByRole("button", { name: "Check" }));
    expect(
      screen.getByText("Enter a valid 6-digit pincode."),
    ).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();

    fetchMock.mockResolvedValue(
      json({
        pincode: "901234",
        serviceable: false,
        cod: false,
        etaFrom: null,
        etaTo: null,
        city: null,
        state: null,
        stateCode: null,
      }),
    );
    await userEvent.clear(screen.getByLabelText("Pincode"));
    await userEvent.type(screen.getByLabelText("Pincode"), "901234");
    await userEvent.click(screen.getByRole("button", { name: "Check" }));
    expect(
      await screen.findByText("Sorry, we do not deliver to 901234 yet."),
    ).toBeInTheDocument();
  });

  it("checks the remembered pincode on load", async () => {
    window.localStorage.setItem("ss_pincode", "560099");
    fetchMock.mockResolvedValue(
      json({
        pincode: "560099",
        serviceable: true,
        cod: false,
        etaFrom: "2026-12-03",
        etaTo: "2026-12-04",
        city: "Bengaluru",
        state: "Karnataka",
        stateCode: "KA",
      }),
    );
    render(<PincodeCheck />);

    expect(
      await screen.findByText(/Cash on delivery not available/),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByLabelText("Pincode")).toHaveValue("560099"),
    );
  });
});
