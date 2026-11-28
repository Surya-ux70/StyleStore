import { describe, expect, it } from "vitest";
import { formatIndianMobile, normaliseIndianMobile } from "./phone";

describe("normaliseIndianMobile", () => {
  it.each([
    ["9876543210", "+919876543210"],
    ["98765 43210", "+919876543210"],
    ["09876543210", "+919876543210"],
    ["919876543210", "+919876543210"],
    ["+91 98765-43210", "+919876543210"],
  ])("accepts %s", (input, expected) => {
    expect(normaliseIndianMobile(input)).toBe(expected);
  });

  // "(+91) ..." is refused because the API refuses it too (a plus that is not the first character).
  it.each(["", "12345", "1234567890", "5876543210", "+449876543210", "++919876543210", "98765abcde", "+9876543210", "(+91) 98765 43210", "9".repeat(40)])(
    "refuses %s",
    (input) => {
      expect(normaliseIndianMobile(input)).toBeNull();
    },
  );
});

describe("formatIndianMobile", () => {
  it("groups the number for reading", () => {
    expect(formatIndianMobile("+919876543210")).toBe("+91 98765 43210");
  });
});
