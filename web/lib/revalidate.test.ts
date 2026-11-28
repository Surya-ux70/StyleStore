import { createHmac } from "node:crypto";
import { describe, expect, it } from "vitest";
import { parseTags, verifyRevalidation } from "./revalidate";

const sign = (secret: string, timestamp: string, body: string) => createHmac("sha256", secret).update(`${timestamp}.${body}`).digest("hex");

describe("verifyRevalidation", () => {
  const body = '{"tags":["product:1","catalog"]}';
  const now = 1_800_000_000;

  it("accepts the worker's signature (same scheme as RevalidatePagesHandler.Sign)", () => {
    expect(verifyRevalidation("s3cret", String(now), body, sign("s3cret", String(now), body), now)).toBe(true);
  });

  it("refuses a wrong secret, a changed body, a missing header and an old or future timestamp", () => {
    const good = sign("s3cret", String(now), body);
    expect(verifyRevalidation("other", String(now), body, good, now)).toBe(false);
    expect(verifyRevalidation("s3cret", String(now), body.replace("1", "2"), good, now)).toBe(false);
    expect(verifyRevalidation("s3cret", null, body, good, now)).toBe(false);
    expect(verifyRevalidation("s3cret", String(now), body, null, now)).toBe(false);
    expect(verifyRevalidation("s3cret", String(now - 301), body, sign("s3cret", String(now - 301), body), now)).toBe(false);
    expect(verifyRevalidation("s3cret", String(now + 301), body, sign("s3cret", String(now + 301), body), now)).toBe(false);
    expect(verifyRevalidation("", String(now), body, good, now)).toBe(false);
    expect(verifyRevalidation("s3cret", "12abc", body, good, now)).toBe(false);
  });
});

describe("parseTags", () => {
  it("keeps distinct, sensible tags", () => {
    expect(parseTags('{"tags":["a","a","b",5,"",null]}')).toEqual(["a", "b"]);
    expect(parseTags("not json")).toEqual([]);
    expect(parseTags('{"tags":"a"}')).toEqual([]);
    expect(parseTags(JSON.stringify({ tags: ["x".repeat(257)] }))).toEqual([]);
  });
});
