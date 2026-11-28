import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, api, resetCsrfToken, waitText } from "./api";

function json(body: unknown, status = 200, headers: Record<string, string> = {}) {
  return new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });
}

describe("api", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("sends GETs with cookies and no CSRF header", async () => {
    fetchMock.mockResolvedValueOnce(json({ ok: true }));

    await expect(api("/api/v1/me")).resolves.toEqual({ ok: true });

    const [, init] = fetchMock.mock.calls[0];
    expect(init.credentials).toBe("include");
    expect(init.headers["X-CSRF-Token"]).toBeUndefined();
  });

  it("fetches the CSRF token once and sends it on every state-changing request", async () => {
    fetchMock
      .mockResolvedValueOnce(json({ token: "t1" }))
      .mockResolvedValueOnce(json({ requestId: "r" }, 202))
      .mockResolvedValueOnce(json(undefined, 204));

    await api("/api/v1/auth/otp/request", { method: "POST", body: { phone: "+919876543210" } });
    await api("/api/v1/auth/logout", { method: "POST" });

    expect(fetchMock.mock.calls.map((c) => c[0])).toEqual(["/api/v1/auth/csrf", "/api/v1/auth/otp/request", "/api/v1/auth/logout"]);
    expect(fetchMock.mock.calls[1][1].headers["X-CSRF-Token"]).toBe("t1");
    expect(fetchMock.mock.calls[1][1].body).toBe(JSON.stringify({ phone: "+919876543210" }));
    expect(fetchMock.mock.calls[2][1].headers["X-CSRF-Token"]).toBe("t1");
  });

  it("retries once with a fresh token when the server refuses the CSRF token", async () => {
    fetchMock
      .mockResolvedValueOnce(json({ token: "stale" }))
      .mockResolvedValueOnce(json({ code: "FORBIDDEN", title: "Missing or invalid CSRF token" }, 403))
      .mockResolvedValueOnce(json({ token: "fresh" }))
      .mockResolvedValueOnce(json({ done: true }));

    await expect(api("/api/v1/me", { method: "PATCH", body: { name: "A" } })).resolves.toEqual({ done: true });
    expect(fetchMock.mock.calls[3][1].headers["X-CSRF-Token"]).toBe("fresh");
  });

  it("turns problem details into an ApiError with the stable code and extras", async () => {
    fetchMock.mockResolvedValueOnce(json({ token: "t" })).mockResolvedValueOnce(
      json({ code: "OTP_INVALID", title: "That code is not right", attemptsLeft: 3, errors: { code: ["bad"] } }, 400),
    );

    const error = await api("/api/v1/auth/otp/verify", { method: "POST", body: {} }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.code).toBe("OTP_INVALID");
    expect(apiError.status).toBe(400);
    expect(apiError.problem.attemptsLeft).toBe(3);
    expect(apiError.fieldError("code")).toBe("bad");
  });

  it("reads Retry-After from the header when the body does not say", async () => {
    fetchMock.mockResolvedValueOnce(json({ code: "RATE_LIMITED", title: "Too many requests" }, 429, { "Retry-After": "42" }));

    const error = (await api("/api/v1/catalog/products").catch((e: unknown) => e)) as ApiError;

    expect(error.problem.retryAfterSeconds).toBe(42);
  });

  it("survives a non-JSON error body", async () => {
    fetchMock.mockResolvedValueOnce(new Response("<html>bad gateway</html>", { status: 502 }));

    const error = (await api("/api/v1/me").catch((e: unknown) => e)) as ApiError;

    expect(error.status).toBe(502);
    expect(error.code).toBe("UNKNOWN");
  });
});

describe("waitText", () => {
  it("speaks in seconds or minutes", () => {
    expect(waitText(30)).toBe("in 30 seconds");
    expect(waitText(900)).toBe("in 15 minutes");
    expect(waitText(undefined)).toBe("in a moment");
  });
});
