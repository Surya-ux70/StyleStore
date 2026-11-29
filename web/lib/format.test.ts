import { describe, expect, it } from "vitest";
import { colourParam, formatDeliveryDate, formatDeliveryRange, formatRupees, percentOff } from "./format";

describe("formatRupees", () => {
  it("shows whole rupees without decimals and paise with two", () => {
    expect(formatRupees(129900)).toBe("₹1,299");
    expect(formatRupees(134950)).toBe("₹1,349.50");
    expect(formatRupees(0)).toBe("₹0");
  });

  it("groups digits the Indian way", () => {
    expect(formatRupees(12999900)).toBe("₹1,29,999");
  });
});

describe("percentOff", () => {
  it("rounds down so the saving is never overstated", () => {
    expect(percentOff(79900, 99900)).toBe(20); // 20.02 %
    expect(percentOff(66700, 100000)).toBe(33); // 33.3 %
    expect(percentOff(99900, 100000)).toBeNull(); // 0.1 % rounds to nothing
  });

  it("is null without a higher compare-at price", () => {
    expect(percentOff(99900, null)).toBeNull();
    expect(percentOff(99900, 99900)).toBeNull();
    expect(percentOff(99900, 50000)).toBeNull();
    expect(percentOff(0, 50000)).toBeNull();
  });
});

describe("delivery dates", () => {
  it("shows the calendar date as written, whatever the browser's time zone", () => {
    expect(formatDeliveryDate("2026-12-03")).toBe("Thu, 3 Dec");
    expect(formatDeliveryRange("2026-12-03", "2026-12-05")).toBe("Thu, 3 Dec – Sat, 5 Dec");
    expect(formatDeliveryRange("2026-12-03", "2026-12-03")).toBe("Thu, 3 Dec");
  });
});

describe("colourParam", () => {
  it("matches the colour keys the API uses in links", () => {
    expect(colourParam("Sky Blue")).toBe("sky-blue");
    expect(colourParam(" Off-White ")).toBe("off-white");
    expect(colourParam("Navy")).toBe("navy");
  });
});
