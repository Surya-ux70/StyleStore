import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { Button } from "./Button";
import { Chip } from "./Chip";
import { Picture } from "./Picture";
import { Price } from "./Price";
import { Sheet } from "./Sheet";
import { TOAST_MS, ToastProvider, useToast } from "./Toast";

describe("Price", () => {
  it("shows the saving with the struck MRP and percent off", () => {
    render(<Price priceMinor={79900} compareAtMinor={99900} />);
    expect(screen.getByText("₹999").closest("s")).not.toBeNull();
    expect(screen.getByText("20% off")).toBeInTheDocument();
    expect(screen.getByText("Sale price")).toHaveClass("sr-only");
  });

  it("shows one price when there is no saving", () => {
    render(<Price priceMinor={99900} compareAtMinor={99900} />);
    expect(screen.queryByText(/off/)).not.toBeInTheDocument();
    expect(screen.getByText("₹999")).toBeInTheDocument();
  });
});

describe("Chip and Button", () => {
  it("announces the selected state and keeps sold-out chips focusable", async () => {
    const onClick = vi.fn();
    render(
      <>
        <Chip label="M" selected />
        <Chip label="L" unavailable onClick={onClick} />
        <Chip label="XL" note="2 left" />
      </>,
    );
    expect(screen.getByRole("button", { name: "M" })).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(screen.getByRole("button", { name: "L" }));
    expect(onClick).toHaveBeenCalled();
    expect(screen.getByRole("button", { name: /XL/ })).toHaveTextContent("2 left");
  });

  it("disables a busy button", () => {
    render(<Button busy>Add to bag</Button>);
    expect(screen.getByRole("button", { name: "Add to bag" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Add to bag" })).toHaveAttribute("aria-busy", "true");
  });
});

describe("Sheet", () => {
  function Harness() {
    const [open, setOpen] = useState(false);
    return (
      <>
        <button type="button" onClick={() => setOpen(true)}>
          Filter
        </button>
        <Sheet open={open} onClose={() => setOpen(false)} title="Filters" footer={<button type="button">Apply</button>}>
          <button type="button">Size M</button>
        </Sheet>
      </>
    );
  }

  it("moves focus in, traps Tab, closes on Escape and gives focus back", async () => {
    render(<Harness />);
    const opener = screen.getByRole("button", { name: "Filter" });
    await userEvent.click(opener);

    const dialog = screen.getByRole("dialog", { name: "Filters" });
    expect(dialog).toHaveAttribute("aria-modal", "true");
    expect(screen.getByRole("button", { name: "Close" })).toHaveFocus();
    expect(document.body.style.overflow).toBe("hidden");

    await userEvent.tab();
    expect(screen.getByRole("button", { name: "Size M" })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole("button", { name: "Apply" })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole("button", { name: "Close" })).toHaveFocus(); // wrapped round
    await userEvent.tab({ shift: true });
    expect(screen.getByRole("button", { name: "Apply" })).toHaveFocus();

    await userEvent.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(opener).toHaveFocus();
    expect(document.body.style.overflow).toBe("");
  });

  it("closes from the close button", async () => {
    render(<Harness />);
    await userEvent.click(screen.getByRole("button", { name: "Filter" }));
    await userEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});

describe("Toast", () => {
  afterEach(() => vi.useRealTimers());

  it("announces a message and removes it after a few seconds", () => {
    vi.useFakeTimers();
    function Saver() {
      const toast = useToast();
      return (
        <button type="button" onClick={() => toast.show("Saved to wishlist")}>
          Save
        </button>
      );
    }

    render(
      <ToastProvider>
        <Saver />
      </ToastProvider>,
    );
    act(() => screen.getByRole("button", { name: "Save" }).click());
    expect(screen.getByRole("status")).toHaveTextContent("Saved to wishlist");
    act(() => vi.advanceTimersByTime(TOAST_MS + 10));
    expect(screen.getByRole("status")).toBeEmptyDOMElement();
  });
});

describe("Picture", () => {
  it("offers AVIF and WebP sources and loads lazily unless it is the main image", () => {
    const keys = { card: { avif: "x-card.avif", webp: "x-card.webp" }, card2x: { avif: "x-card2x.avif", webp: "x-card2x.webp" } };
    const { container, rerender } = render(<Picture keys={keys} variants={["card", "card2x"]} sizes="50vw" alt="Navy shirt" />);
    expect(container.querySelector('source[type="image/avif"]')).toHaveAttribute("srcset", "/media/x-card.avif 480w, /media/x-card2x.avif 960w");
    expect(screen.getByRole("img", { name: "Navy shirt" })).toHaveAttribute("loading", "lazy");

    rerender(<Picture keys={keys} variants={["card", "card2x"]} sizes="50vw" alt="Navy shirt" priority />);
    expect(screen.getByRole("img", { name: "Navy shirt" })).toHaveAttribute("loading", "eager");
  });

  it("shows only the grey box before the photo is processed", () => {
    const { container } = render(<Picture keys={null} variants={["card"]} sizes="50vw" alt="Shirt" />);
    expect(container.querySelector("img")).toBeNull();
  });
});
