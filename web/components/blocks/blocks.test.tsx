import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { ProductCard as Card, StoreBlock } from "@/lib/store/types";
import { ProductCard } from "../listing/ProductCard";
import { StoreProviders } from "../store/StoreProviders";
import { Blocks } from "./Blocks";
import { HeroCarousel } from "./HeroCarousel";

const getProducts = vi.fn();
vi.mock("@/lib/store/server", () => ({ getProducts: (...args: unknown[]) => getProducts(...args) }));

const { ProductRail } = await import("./ProductRail");

const card: Card = {
  id: "p1",
  slug: "oxford-shirt",
  title: "Oxford Shirt",
  priceMinor: 79900,
  compareAtMinor: 99900,
  image: { key: "o/1", alt: "Oxford shirt in navy", variants: { card: { avif: "p/1-card.avif", webp: "p/1-card.webp" } } },
  hoverImage: { key: "o/2", alt: "Back view", variants: { card: { avif: "p/2-card.avif", webp: "p/2-card.webp" } } },
  colours: [
    { name: "Navy", swatchHex: "#1f2a44" },
    { name: "White", swatchHex: "#ffffff" },
    { name: "Black", swatchHex: "#000000" },
    { name: "Olive", swatchHex: "#556b2f" },
    { name: "Sky Blue", swatchHex: "#87ceeb" },
  ],
};

describe("ProductCard", () => {
  it("links to the product and shows price, saving, second photo and colour dots", () => {
    const { container } = render(<ProductCard card={card} priority />);
    expect(screen.getByRole("link")).toHaveAttribute("href", "/products/oxford-shirt");
    expect(screen.getByRole("heading", { name: "Oxford Shirt" })).toBeInTheDocument();
    expect(screen.getAllByText("20% off")).toHaveLength(2); // badge and price line
    expect(screen.getByRole("img", { name: "Oxford shirt in navy" })).toHaveAttribute("loading", "eager");
    expect(container.querySelectorAll("img")).toHaveLength(2);
    expect(screen.getByLabelText("5 colours")).toHaveTextContent("+1");
  });

  it("has no badge or dots for a full-price, single-colour product", () => {
    render(<ProductCard card={{ ...card, compareAtMinor: null, colours: [card.colours[0]], hoverImage: null }} />);
    expect(screen.queryByText(/off/)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/colours/)).not.toBeInTheDocument();
  });
});

describe("HeroCarousel", () => {
  const slides = [
    { desktopImageKey: "banner/aa-large.webp", mobileImageKey: "banner/bb-card2x.webp", alt: "Linen on the beach", headline: "Summer linen", subheadline: null, ctaLabel: "Shop now", href: "/collections/linen" },
    { desktopImageKey: "banner/cc-large.webp", mobileImageKey: "banner/dd-card2x.webp", alt: "Denim", headline: null, subheadline: null, ctaLabel: null, href: "/collections/jeans" },
  ];

  it("serves the phone crop by default and the wide crop from 768 px, loading only the first slide eagerly", () => {
    const { container } = render(<HeroCarousel slides={slides} />);
    const first = container.querySelectorAll("picture")[0];
    const sources = first.querySelectorAll("source");
    expect(sources[0]).toHaveAttribute("media", "(min-width: 768px)");
    expect(sources[0].getAttribute("srcset")).toContain("banner/aa-large.avif 1920w");
    expect(sources[2].getAttribute("srcset")).toContain("banner/bb-card2x.avif 960w");
    expect(within(first).getByRole("img", { name: "Linen on the beach" })).toHaveAttribute("fetchpriority", "high");
    expect(screen.getByRole("img", { name: "Denim" })).toHaveAttribute("loading", "lazy");
    expect(screen.getByRole("heading", { name: "Summer linen" })).toBeInTheDocument();
    expect(screen.getAllByRole("link")[0]).toHaveAttribute("href", "/collections/linen");
  });

  it("has a dot per slide and marks the current one", async () => {
    const scrollTo = vi.fn();
    Element.prototype.scrollTo = scrollTo;
    render(<HeroCarousel slides={slides} />);
    expect(screen.getByRole("button", { name: "Show slide 1" })).toHaveAttribute("aria-current", "true");
    await userEvent.click(screen.getByRole("button", { name: "Show slide 2" }));
    expect(scrollTo).toHaveBeenCalled();
  });
});

describe("Blocks", () => {
  const blocks: StoreBlock[] = [
    { id: "1", type: "category_tiles", data: { title: "Shop by category", tiles: [{ id: "c1", slug: "shirts", name: "Shirts", imageKey: "c/s-card.webp", href: "/collections/shirts" }] } },
    { id: "2", type: "offer_strip", data: { text: "Flat 20% off", href: "/collections/sale" } },
    { id: "3", type: "image_grid", data: { title: null, columns: 3, items: [{ imageKey: "banner/x-large.webp", alt: "Weekend", caption: "Weekend edit", href: null }] } },
    { id: "4", type: "looks_rail", data: { title: "Shop the look", limit: 6 } },
    { id: "5", type: "text", data: { title: "Our promise", markdown: "## Returns\n\nWithin **7 days**. <script>alert(1)</script> [Help](javascript:alert(1))" } },
  ];

  it("renders each block in order and leaves the looks rail out until looks exist", () => {
    render(<Blocks blocks={blocks} />);
    expect(screen.getByRole("link", { name: "Shirts" })).toHaveAttribute("href", "/collections/shirts");
    expect(screen.getByRole("link", { name: "Flat 20% off" })).toHaveAttribute("href", "/collections/sale");
    expect(screen.getByText("Weekend edit")).toBeInTheDocument();
    expect(screen.queryByText("Shop the look")).not.toBeInTheDocument();
  });

  it("renders Markdown without raw HTML or script links", () => {
    const { container } = render(<Blocks blocks={[blocks[4]]} />);
    expect(screen.getByRole("heading", { name: "Returns" })).toBeInTheDocument();
    expect(screen.getByText("7 days").tagName).toBe("STRONG");
    expect(container.querySelector("script")).toBeNull();
    expect(screen.getByText("Help").closest("a")?.getAttribute("href") ?? "").not.toContain("javascript");
  });
});

describe("ProductRail", () => {
  it("shows the collection's products with a View all link, and nothing when it is empty", async () => {
    getProducts.mockResolvedValueOnce({ items: [card], nextCursor: null, total: 1 });
    render(<StoreProviders>{await ProductRail({ title: "New drops", href: "/collections/new-drops", query: "collection=new-drops&limit=8" })}</StoreProviders>);
    expect(getProducts).toHaveBeenCalledWith("collection=new-drops&limit=8");
    expect(screen.getByRole("heading", { name: "New drops" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "View all" })).toHaveAttribute("href", "/collections/new-drops");

    getProducts.mockResolvedValueOnce({ items: [], nextCursor: null, total: 0 });
    expect(await ProductRail({ title: "Empty", href: "/x", query: "collection=x" })).toBeNull();
  });
});
