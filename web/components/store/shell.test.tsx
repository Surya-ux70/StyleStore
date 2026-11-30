import { act, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { MenuItem } from "@/lib/store/types";
import { BagDrawer } from "../bag/BagDrawer";
import { BagProvider } from "../bag/BagProvider";
import { ToastProvider } from "../ui/Toast";
import { Tabs } from "./BottomTabs";
import { EMPTY_CART } from "@/lib/store/cart";
import { CustomerProvider } from "./CustomerProvider";
import { MenuDrawer } from "./MenuDrawer";
import { OfferStrip, ROTATE_MS } from "./OfferStrip";
import { ShellProvider, useShell } from "./ShellProvider";
import { WishlistProvider } from "./WishlistProvider";
import { TopBar } from "./TopBar";

vi.mock("next/navigation", () => ({
  usePathname: () => "/",
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
}));

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });

const menu: MenuItem[] = [
  {
    type: "category",
    slug: "shirts",
    name: "Shirts",
    href: "/collections/shirts",
    imageKey: "c/shirts-card.webp",
    children: [
      {
        type: "category",
        slug: "linen",
        name: "Linen shirts",
        href: "/collections/linen",
        imageKey: null,
        children: [],
      },
    ],
  },
  {
    type: "category",
    slug: "jeans",
    name: "Jeans",
    href: "/collections/jeans",
    imageKey: null,
    children: [],
  },
  {
    type: "collection",
    slug: "bestsellers",
    name: "Bestsellers",
    href: "/collections/bestsellers",
    imageKey: null,
    children: [],
  },
];

function Shell({ children }: { children: React.ReactNode }) {
  return (
    <CustomerProvider>
      <ToastProvider>
        <WishlistProvider>
          <BagProvider>
            <ShellProvider>{children}</ShellProvider>
          </BagProvider>
        </WishlistProvider>
      </ToastProvider>
    </CustomerProvider>
  );
}

describe("store shell", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    fetchMock.mockImplementation(async () =>
      json({ code: "UNAUTHENTICATED" }, 401),
    );
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("opens the menu drawer from the top bar, expands a category and closes when a link is followed", async () => {
    render(
      <Shell>
        <TopBar />
        <MenuDrawer menu={menu} />
      </Shell>,
    );

    await userEvent.click(screen.getByRole("button", { name: "Open menu" }));
    const drawer = screen.getByRole("dialog", { name: "Menu" });
    expect(within(drawer).getByRole("link", { name: /Jeans/ })).toHaveAttribute(
      "href",
      "/collections/jeans",
    );
    expect(
      within(drawer).getByRole("link", { name: "Bestsellers" }),
    ).toHaveAttribute("href", "/collections/bestsellers");

    const shirts = within(drawer).getByRole("button", { name: /Shirts/ });
    expect(shirts).toHaveAttribute("aria-expanded", "false");
    await userEvent.click(shirts);
    expect(shirts).toHaveAttribute("aria-expanded", "true");
    expect(
      within(drawer).getByRole("link", { name: "All shirts" }),
    ).toHaveAttribute("href", "/collections/shirts");

    await userEvent.click(
      within(drawer).getByRole("link", { name: "Linen shirts" }),
    );
    expect(
      screen.queryByRole("dialog", { name: "Menu" }),
    ).not.toBeInTheDocument();
  });

  it("offers sign-in from the drawer to a signed-out shopper", async () => {
    render(
      <Shell>
        <TopBar />
        <MenuDrawer menu={menu} />
      </Shell>,
    );
    await userEvent.click(screen.getByRole("button", { name: "Open menu" }));
    await userEvent.click(
      await within(screen.getByRole("dialog", { name: "Menu" })).findByRole(
        "button",
        { name: "Sign in" },
      ),
    );
    expect(
      await screen.findByRole("dialog", {
        name: /Sign in or create an account/,
      }),
    ).toBeInTheDocument();
  });

  it("opens the bag drawer from the top bar and the tab bar, with the count when there is one", async () => {
    fetchMock.mockImplementation(async (url: string) =>
      url === "/api/v1/cart"
        ? json({ ...EMPTY_CART, itemCount: 3 })
        : json({ code: "UNAUTHENTICATED" }, 401),
    );
    render(
      <Shell>
        <TopBar />
        <Tabs pathname="/" />
        <BagDrawer />
      </Shell>,
    );
    const [top, tab] = await screen.findAllByRole("button", {
      name: "Bag, 3 items",
    });
    await userEvent.click(top);
    expect(
      screen.getByRole("dialog", { name: "Your bag (3)" }),
    ).toBeInTheDocument();
    await userEvent.click(
      within(screen.getByRole("dialog", { name: "Your bag (3)" })).getByRole(
        "button",
        { name: /Close/ },
      ),
    );
    await userEvent.click(tab);
    expect(
      screen.getByRole("dialog", { name: "Your bag (3)" }),
    ).toBeInTheDocument();
  });

  it("marks the current tab and opens the menu from the tab bar", async () => {
    function MenuState() {
      return <p>{useShell().menuOpen ? "menu open" : "menu closed"}</p>;
    }

    render(
      <Shell>
        <Tabs pathname="/new" />
        <MenuState />
      </Shell>,
    );
    expect(screen.getByRole("link", { name: "New" })).toHaveAttribute(
      "aria-current",
      "page",
    );
    expect(screen.getByRole("link", { name: "Home" })).not.toHaveAttribute(
      "aria-current",
    );
    await userEvent.click(screen.getByRole("button", { name: "Menu" }));
    expect(screen.getByText("menu open")).toBeInTheDocument();
  });
});

describe("OfferStrip", () => {
  afterEach(() => vi.useRealTimers());

  const offers = [
    { text: "Flat 20% off shirts", href: "/collections/shirts" },
    { text: "Cash on delivery available", href: null },
  ];

  it("rotates the messages and stops when the shopper uses the arrows", async () => {
    vi.useFakeTimers();
    render(<OfferStrip offers={offers} />);
    expect(
      screen.getByRole("link", { name: "Flat 20% off shirts" }),
    ).toHaveAttribute("href", "/collections/shirts");

    act(() => vi.advanceTimersByTime(ROTATE_MS));
    expect(screen.getByText("Cash on delivery available")).toBeInTheDocument();

    act(() => screen.getByRole("button", { name: "Next offer" }).click());
    expect(screen.getByText("Flat 20% off shirts")).toBeInTheDocument();
    act(() => vi.advanceTimersByTime(ROTATE_MS * 3));
    expect(screen.getByText("Flat 20% off shirts")).toBeInTheDocument(); // stopped
  });

  it("shows nothing without offers and no arrows for a single one", () => {
    const { container, rerender } = render(<OfferStrip offers={[]} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<OfferStrip offers={[offers[1]]} />);
    expect(
      screen.queryByRole("button", { name: "Next offer" }),
    ).not.toBeInTheDocument();
  });
});
