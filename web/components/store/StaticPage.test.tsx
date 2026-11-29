import { render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const getPage = vi.fn();
const notFound = vi.fn(() => {
  throw new Error("NEXT_NOT_FOUND");
});
vi.mock("@/lib/store/server", () => ({ getPage: (...args: unknown[]) => getPage(...args), getProducts: vi.fn() }));
vi.mock("next/navigation", () => ({ notFound: () => notFound() }));

const { StaticPage } = await import("./StaticPage");

describe("StaticPage", () => {
  beforeEach(() => {
    getPage.mockReset();
    notFound.mockClear();
  });

  it("shows a published page's title and Markdown", async () => {
    getPage.mockResolvedValue({ page: { key: "returns-policy", title: "Returns and exchanges", blocks: [{ id: "b1", type: "text", data: { title: null, markdown: "- Return within **7 days**" } }] }, reachable: true });

    render(await StaticPage({ pageKey: "returns-policy" }));

    expect(getPage).toHaveBeenCalledWith("returns-policy");
    expect(screen.getByRole("heading", { level: 1, name: "Returns and exchanges" })).toBeInTheDocument();
    expect(screen.getByText("7 days").tagName).toBe("STRONG");
  });

  it("is a 404 for drafts, unknown keys and the reserved home and navigation keys", async () => {
    getPage.mockResolvedValue({ page: null, reachable: true });
    await expect(StaticPage({ pageKey: "about" })).rejects.toThrow("NEXT_NOT_FOUND");
    await expect(StaticPage({ pageKey: "navigation" })).rejects.toThrow("NEXT_NOT_FOUND");
    await expect(StaticPage({ pageKey: "home" })).rejects.toThrow("NEXT_NOT_FOUND");
    expect(getPage).toHaveBeenCalledTimes(1); // reserved keys never reach the API
  });

  it("says the page could not be loaded when the API is down, rather than claiming it does not exist", async () => {
    getPage.mockResolvedValue({ page: null, reachable: false });
    render(await StaticPage({ pageKey: "terms" }));
    expect(screen.getByText(/could not be loaded/)).toBeInTheDocument();
    expect(notFound).not.toHaveBeenCalled();
  });
});
