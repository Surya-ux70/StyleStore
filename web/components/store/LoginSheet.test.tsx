import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, resetCsrfToken } from "@/lib/api";
import { LoginSheet, signInMessage } from "./LoginSheet";

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

describe("LoginSheet", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("asks for a code, then signs in as soon as six digits are in", async () => {
    const customer = { id: "c1", phone: "+919876543210", name: null, email: null, savedSizes: {} };
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json({ requestId: "req-1", resendAfterSeconds: 30 }, 202))
      .mockResolvedValueOnce(json({ customer }));
    const onSignedIn = vi.fn();
    const onClose = vi.fn();
    render(<LoginSheet open onClose={onClose} onSignedIn={onSignedIn} />);

    await userEvent.type(screen.getByLabelText("Mobile number"), "98765 43210");
    await userEvent.click(screen.getByRole("button", { name: "Get code" }));

    expect(await screen.findByText(/Sent to \+91 98765 43210/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Resend code in 30s/ })).toBeDisabled();
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ phone: "+919876543210" });

    await userEvent.keyboard("123456");

    await waitFor(() => expect(onSignedIn).toHaveBeenCalledWith(customer));
    expect(onClose).toHaveBeenCalled();
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toEqual({ requestId: "req-1", code: "123456" });
  });

  it("says what is wrong with the number before calling the API", async () => {
    render(<LoginSheet open onClose={() => {}} onSignedIn={() => {}} />);

    await userEvent.type(screen.getByLabelText("Mobile number"), "12345");
    await userEvent.click(screen.getByRole("button", { name: "Get code" }));

    expect(screen.getByRole("alert")).toHaveTextContent("valid 10-digit mobile number");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("shows how many tries are left after a wrong code and clears the boxes", async () => {
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json({ requestId: "req-1", resendAfterSeconds: 30 }, 202))
      .mockResolvedValueOnce(json({ code: "OTP_INVALID", title: "That code is not right", attemptsLeft: 4 }, 400));
    render(<LoginSheet open onClose={() => {}} onSignedIn={() => {}} />);
    await userEvent.type(screen.getByLabelText("Mobile number"), "9876543210");
    await userEvent.click(screen.getByRole("button", { name: "Get code" }));
    await screen.findByText(/Sent to/);

    await userEvent.keyboard("000000");

    expect(await screen.findByRole("alert")).toHaveTextContent("4 tries left");
    expect(screen.getByLabelText("Verification code digit 1 of 6")).toHaveValue("");
  });

  it("renders nothing when closed", () => {
    const { container } = render(<LoginSheet open={false} onClose={() => {}} onSignedIn={() => {}} />);

    expect(container).toBeEmptyDOMElement();
  });
});

describe("signInMessage", () => {
  const problem = (code: string, extra: object = {}) => new ApiError({ status: 400, code, title: "t", ...extra });

  it.each([
    [problem("OTP_EXPIRED"), "expired"],
    [problem("OTP_LOCKED", { retryAfterSeconds: 900 }), "in 15 minutes"],
    [problem("RATE_LIMITED", { retryAfterSeconds: 20 }), "in 20 seconds"],
    [problem("SMS_UNAVAILABLE"), "could not send the SMS"],
    [problem("OTP_INVALID", { attemptsLeft: 1 }), "1 try left"],
    [problem("VALIDATION_FAILED", { errors: { phone: ["Enter a valid number."] } }), "Enter a valid number."],
    [new TypeError("network"), "connection"],
  ])("explains %s", (error, text) => {
    expect(signInMessage(error)).toContain(text);
  });
});
