import { describe, expect, it } from "vitest";
import { clearDigit, isComplete, placeDigits } from "./otp";

describe("placeDigits", () => {
  it("puts a typed digit in its box and moves on", () => {
    expect(placeDigits("12", 2, "3")).toEqual({ value: "123", focus: 3 });
  });

  it("fills every box from the start when a whole code is pasted into any box", () => {
    expect(placeDigits("", 3, "123456")).toEqual({ value: "123456", focus: 5 });
    expect(placeDigits("9", 0, "Your code is 482 913")).toEqual({ value: "482913", focus: 5 });
  });

  it("fills from the box when part of a code is pasted", () => {
    expect(placeDigits("12", 2, "34")).toEqual({ value: "1234", focus: 4 });
  });

  it("ignores anything that is not a digit", () => {
    expect(placeDigits("12", 2, "a")).toEqual({ value: "12", focus: 2 });
  });

  it("replaces a digit in the middle", () => {
    expect(placeDigits("123456", 2, "9").value).toBe("129456");
  });
});

describe("clearDigit and isComplete", () => {
  it("clears one box", () => {
    expect(clearDigit("123", 2)).toBe("12");
    expect(clearDigit("123456", 2)).toBe("12 456");
  });

  it("knows when all six digits are in", () => {
    expect(isComplete("123456")).toBe(true);
    expect(isComplete("12345")).toBe(false);
    expect(isComplete("12 456")).toBe(false);
  });
});
