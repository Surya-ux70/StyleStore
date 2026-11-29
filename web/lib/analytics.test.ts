import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { analytics, rupees, track } from "./analytics";

describe("analytics", () => {
  const gtag = vi.fn();
  const plausible = vi.fn();

  beforeEach(() => {
    gtag.mockReset();
    plausible.mockReset();
  });

  afterEach(() => {
    delete window.gtag;
    delete window.plausible;
  });

  const item = { item_id: "p1", item_name: "Oxford Shirt", price: rupees(129900) };

  it("does nothing when no tool is configured", () => {
    expect(() => track("view_item", { value: 1 })).not.toThrow();
  });

  it("sends GA4 events with the currency and items", () => {
    window.gtag = gtag;
    analytics.addToCart({ ...item, quantity: 2, item_variant: "Navy / M" });
    expect(gtag).toHaveBeenCalledWith("event", "add_to_cart", { currency: "INR", value: 2598, items: [{ ...item, quantity: 2, item_variant: "Navy / M" }] });
  });

  it("sends Plausible custom events with flat properties only", () => {
    window.plausible = plausible;
    analytics.viewItemList("/collections/shirts", [item, { ...item, item_id: "p2" }]);
    expect(plausible).toHaveBeenCalledWith("view_item_list", { props: { items: 2, item_id: "p1", list: "/collections/shirts" } });
  });

  it("keeps list events small and never lets a broken tool break the page", () => {
    window.gtag = gtag;
    analytics.viewItemList("/new", Array.from({ length: 60 }, (_, i) => ({ ...item, item_id: `p${i}` })));
    expect(gtag.mock.calls[0][2].items).toHaveLength(24);

    window.gtag = () => {
      throw new Error("blocked");
    };
    expect(() => analytics.viewItem(item)).not.toThrow();
  });

  it("converts paise to rupees", () => {
    expect(rupees(134950)).toBe(1349.5);
  });
});
