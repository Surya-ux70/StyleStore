import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetCsrfToken } from "@/lib/api";
import { blockErrors, firstLine, fromLocalInput, newBlock, newBlockId, scheduleState, summary, toLocalInput } from "@/lib/admin/blocks";
import { MediaPicker, pickKey } from "../media/MediaPicker";
import { ConfirmProvider } from "../ui/ConfirmDialog";
import { ToastProvider } from "../ui/Toasts";
import { NavigationEditor } from "./NavigationEditor";
import { PageEditor, type AdminPage } from "./PageEditor";

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const renderAdmin = (ui: ReactElement) =>
  render(
    <ToastProvider>
      <ConfirmProvider>{ui}</ConfirmProvider>
    </ToastProvider>,
  );

const choices = { categories: [{ id: "c1", parentId: null, slug: "shirts", name: "Shirts", imageKey: null, sortOrder: 0, productCount: 3, children: [] }], collections: [{ id: "col1", title: "New drops" }] };

const home: AdminPage = { key: "home", title: "Home", draftBlocks: [], publishedBlocks: [], publishedAt: null, updatedAt: "", hasUnpublishedChanges: true };

describe("block helpers", () => {
  it("makes new blocks with sensible defaults and short summaries", () => {
    const rail = newBlock("product_rail", "b1");
    expect(rail).toEqual({ id: "b1", type: "product_rail", data: { title: "New drops", collectionId: "", limit: 12 }, startsAt: null, endsAt: null });
    expect(summary(newBlock("hero", "b2"))).toBe("1 slide");
    expect(summary(newBlock("image_grid", "b3"))).toBe("1 images in 2 columns");
    expect(newBlockId()).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
  });

  it("summarises a text block by its heading or its first line", () => {
    expect(newBlock("text", "t1").data).toEqual({ title: "", markdown: "" });
    expect(summary({ ...newBlock("text", "t2"), data: { title: "", markdown: "\n\n## Shipping policy\n\n- We deliver" } } as never)).toBe("Shipping policy");
    expect(summary({ ...newBlock("text", "t3"), data: { title: "Our promise", markdown: "## Returns" } } as never)).toBe("Our promise");
    expect(firstLine("x".repeat(80))).toHaveLength(60);
  });

  it("converts schedule times and tells where a block is in its schedule", () => {
    const iso = fromLocalInput("2026-12-01T09:30")!;
    expect(toLocalInput(iso)).toBe("2026-12-01T09:30");
    expect(fromLocalInput("")).toBeNull();
    const now = new Date("2026-12-05T00:00:00Z");
    expect(scheduleState({ startsAt: null, endsAt: null }, now)).toBe("always");
    expect(scheduleState({ startsAt: "2026-12-10T00:00:00Z", endsAt: null }, now)).toBe("scheduled");
    expect(scheduleState({ startsAt: "2026-12-01T00:00:00Z", endsAt: "2026-12-06T00:00:00Z" }, now)).toBe("showing");
    expect(scheduleState({ startsAt: null, endsAt: "2026-12-04T00:00:00Z" }, now)).toBe("ended");
  });

  it("picks out one block's errors", () => {
    const errors = { "blocks[1].data.slides[0].href": ["A store path"], "blocks[10].data.text": ["x"], "blocks[1]": ["Each block…"], title: ["t"] };
    expect(blockErrors(errors, 1)).toEqual([
      ["data.slides[0].href", "A store path"],
      ["block", "Each block…"],
    ]);
  });

  it("hands back the preferred size's key", () => {
    expect(pickKey({ thumb: { webp: "t.webp" }, large: { webp: "l.webp", avif: "l.avif" } }, ["large", "medium"])).toBe("l.webp");
    expect(pickKey({ thumb: { webp: "t.webp" } }, ["large"])).toBe("t.webp");
    expect(pickKey({}, ["large"])).toBeNull();
  });
});

describe("page builder", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("adds a block, shows the API's problems on it, then saves and publishes", async () => {
    let puts = 0;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/pages/home" && init?.method === "GET") return json(home);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/pages/home" && init?.method === "PUT") {
        puts++;
        const body = JSON.parse(String(init.body));
        return puts === 1
          ? json({ code: "VALIDATION_FAILED", title: "Invalid", errors: { "blocks[0].data.href": ["A store path starting with / or an https:// link."] } }, 400)
          : json({ ...home, title: body.title, draftBlocks: body.blocks });
      }
      if (url === "/api/v1/admin/pages/home/publish") return json({ ...home, publishedAt: "2026-11-28T10:00:00Z", hasUnpublishedChanges: false, draftBlocks: [] });
      throw new Error(url);
    });
    const onChanged = vi.fn();
    renderAdmin(<PageEditor pageKey="home" choices={choices} onChanged={onChanged} />);

    await screen.findByText("Never published");
    await userEvent.selectOptions(screen.getByLabelText("Add a block"), "offer_strip");
    await userEvent.click(screen.getByRole("button", { name: "Add" }));
    await userEvent.type(screen.getByLabelText("Text"), "Flat 20% off");
    await userEvent.type(screen.getByLabelText("Link (optional)"), "javascript:alert(1)");
    await userEvent.click(screen.getByRole("button", { name: "Save draft" }));

    expect(await screen.findByText("Needs attention")).toBeInTheDocument();
    expect(screen.getByLabelText("Link (optional)")).toHaveAccessibleDescription("A store path starting with / or an https:// link.");
    expect(screen.getByText("Needs attention")).toBeInTheDocument();
    const sent = JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/pages/home" && i?.method === "PUT")![1].body);
    expect(sent.blocks[0]).toMatchObject({ type: "offer_strip", data: { text: "Flat 20% off", href: "javascript:alert(1)" }, startsAt: null, endsAt: null });
    expect(sent.blocks[0].id).toMatch(/^[0-9a-f-]{36}$/);

    await userEvent.clear(screen.getByLabelText("Link (optional)"));
    await userEvent.type(screen.getByLabelText("Link (optional)"), "/collections/sale");
    await userEvent.click(screen.getByRole("button", { name: "Save draft" }));
    await waitFor(() => expect(screen.queryByText("Needs attention")).not.toBeInTheDocument());

    await userEvent.click(screen.getByRole("button", { name: "Publish" }));
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Publish" }));
    expect(await screen.findByText(/^Published /)).toBeInTheDocument();
    expect(onChanged).toHaveBeenCalled();
  });

  it("previews the draft as of a chosen time", async () => {
    const draft = { ...home, draftBlocks: [{ id: "b1", type: "offer_strip" as const, data: { text: "Weekend sale" }, startsAt: "2026-12-05T00:00:00Z", endsAt: null }] };
    fetchMock.mockImplementation(async (url: string) => {
      if (url === "/api/v1/admin/pages/home") return json(draft);
      if (url.startsWith("/api/v1/admin/pages/home/preview")) return json({ key: "home", title: "Home", blocks: url.includes("?at=") ? [{ id: "b1", type: "offer_strip", data: { text: "Weekend sale" } }] : [] });
      throw new Error(url);
    });
    renderAdmin(<PageEditor pageKey="home" choices={choices} onChanged={vi.fn()} />);

    expect(await screen.findByText("Scheduled")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Preview" }));
    expect(await screen.findByText("Nothing shows at that time.")).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("Preview as of (optional)"), "2026-12-06T10:00");
    await userEvent.click(screen.getByRole("button", { name: "Preview" }));
    expect(await within(screen.getByRole("region", { name: "Preview" })).findByText("Weekend sale")).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([u]) => String(u).includes("preview?at=2026-12-06"))).toBe(true);
  });

  it("chooses a desktop banner from the library and returns its large size", async () => {
    const banner = (id: string, crop: string, status = "ready") => ({ id, purpose: "banner", productId: null, colourId: null, kind: "packshot", status, alt: `${crop} ${id}`, sortOrder: 0, variantKeys: { thumb: { webp: `${id}-thumb.webp` }, large: { webp: `${id}-large.webp` } }, width: 1920, height: 1080, failureReason: null, fileName: `${id}.jpg`, crop, createdAt: "" });
    fetchMock.mockResolvedValue(json({ items: [banner("a", "desktop"), banner("b", "mobile"), banner("c", "desktop", "processing")] }));
    const onPick = vi.fn();
    renderAdmin(<MediaPicker title="Desktop banner" purposes={["banner"]} crop="desktop" sizes={["large"]} onPick={onPick} onClose={vi.fn()} />);

    const choices = await screen.findAllByRole("button", { name: /^Use / });
    expect(choices).toHaveLength(1); // ready desktop banners only
    await userEvent.click(choices[0]);
    expect(onPick).toHaveBeenCalledWith("a-large.webp", expect.objectContaining({ id: "a" }));
  });

  it("edits the menu and the offer strip", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/navigation" && init?.method === "GET") return json({ menu: null, offers: [], publishedAt: null });
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/navigation") return json({ menu: [], offers: [], publishedAt: "now" });
      throw new Error(url);
    });
    renderAdmin(<NavigationEditor choices={choices} />);

    await userEvent.click(await screen.findByLabelText("My own list"));
    await userEvent.click(screen.getByRole("button", { name: "Add entry" }));
    await userEvent.selectOptions(screen.getByLabelText("Category"), "c1");
    await userEvent.click(screen.getByRole("button", { name: "Add entry" }));
    const entries = within(screen.getByRole("list", { name: "Menu entries" })).getAllByRole("listitem");
    await userEvent.selectOptions(within(entries[1]).getByLabelText("Entry"), "link");
    await userEvent.type(within(entries[1]).getByLabelText("Label"), "Track order");
    await userEvent.type(within(entries[1]).getByLabelText("Link"), "/track");
    await userEvent.click(screen.getByRole("button", { name: "Move entry 2 up" }));
    await userEvent.click(screen.getByRole("button", { name: "Add offer" }));
    await userEvent.type(screen.getByLabelText("Offer 1"), "Free shipping above ₹999");
    await userEvent.click(screen.getByRole("button", { name: "Save navigation" }));

    await waitFor(() => expect(fetchMock.mock.calls.some(([u, i]) => u === "/api/v1/admin/navigation" && i?.method === "PUT")).toBe(true));
    const body = JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/navigation" && i?.method === "PUT")![1].body);
    expect(body).toEqual({
      menu: [
        { type: "link", label: "Track order", href: "/track" },
        { type: "category", id: "c1" },
      ],
      offers: [{ text: "Free shipping above ₹999", href: null }],
    });
  });
});

describe("text block", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("writes Markdown, previews it and saves it with the page", async () => {
    const about: AdminPage = { ...home, key: "about", title: "About us" };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url === "/api/v1/admin/pages/about" && init?.method === "GET") return json(about);
      if (url === "/api/v1/auth/csrf") return json({ token: "csrf" });
      if (url === "/api/v1/admin/pages/about" && init?.method === "PUT") return json({ ...about, draftBlocks: JSON.parse(String(init.body)).blocks });
      throw new Error(url);
    });
    renderAdmin(<PageEditor pageKey="about" choices={choices} onChanged={vi.fn()} />);

    await screen.findByText("Never published");
    await userEvent.selectOptions(screen.getByLabelText("Add a block"), "text");
    await userEvent.click(screen.getByRole("button", { name: "Add" }));
    await userEvent.type(screen.getByLabelText("Text"), "## Our story{enter}{enter}Made in **Tiruppur**.");
    await userEvent.click(within(screen.getByRole("group", { name: "Text view" })).getByRole("button", { name: "Preview" }));

    const preview = screen.getByTestId("text-preview");
    expect(within(preview).getByRole("heading", { name: "Our story" })).toBeInTheDocument();
    expect(within(preview).getByText("Tiruppur").tagName).toBe("STRONG");

    await userEvent.click(screen.getByRole("button", { name: "Save draft" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([u, i]) => u === "/api/v1/admin/pages/about" && i?.method === "PUT")).toBe(true));
    const sent = JSON.parse(fetchMock.mock.calls.find(([u, i]) => u === "/api/v1/admin/pages/about" && i?.method === "PUT")![1].body);
    expect(sent.blocks[0]).toMatchObject({ type: "text", data: { markdown: "## Our story\n\nMade in **Tiruppur**." } });
  });
});
