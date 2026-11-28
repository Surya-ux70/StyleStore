import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, resetCsrfToken } from "@/lib/api";
import { AdminLogin, adminSignInMessage, groupSecret } from "./AdminLogin";
import { passwordProblem } from "./PasswordForms";

const replace = vi.fn();
vi.mock("next/navigation", () => ({ useRouter: () => ({ replace, push: vi.fn() }), useSearchParams: () => new URLSearchParams() }));
vi.mock("qrcode", () => ({ default: { toDataURL: vi.fn().mockResolvedValue("data:image/png;base64,QR") } }));

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

async function enterPassword() {
  await userEvent.type(screen.getByLabelText("Email"), "owner@example.com");
  await userEvent.type(screen.getByLabelText("Password"), "correct horse battery");
  await userEvent.click(screen.getByRole("button", { name: "Continue" }));
}

describe("AdminLogin", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    resetCsrfToken();
    replace.mockReset();
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("on first sign-in shows the QR code and recovery codes, and only takes a code once they are saved", async () => {
    const codes = Array.from({ length: 10 }, (_, i) => `aaaa${i}-bbbbb`);
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json({ challengeId: "ch-1", needsTotpSetup: true }))
      .mockResolvedValueOnce(json({ otpauthUri: "otpauth://totp/x", secret: "JBSWY3DPEHPK3PXP", recoveryCodes: codes }))
      .mockResolvedValueOnce(json({ admin: {}, recoveryCodesLeft: null }));
    render(<AdminLogin />);

    await enterPassword();

    expect(await screen.findByText("Set up two-factor sign-in")).toBeInTheDocument();
    expect(await screen.findByAltText(/QR code/)).toHaveAttribute("src", "data:image/png;base64,QR");
    expect(screen.getByText("JBSW Y3DP EHPK 3PXP")).toBeInTheDocument();
    expect(screen.getByLabelText("Recovery codes").querySelectorAll("li")).toHaveLength(10);
    expect(screen.getByLabelText("Authenticator code digit 1 of 6")).toBeDisabled();

    await userEvent.click(screen.getByLabelText("I have saved my recovery codes"));
    await userEvent.click(screen.getByLabelText("Authenticator code digit 1 of 6"));
    await userEvent.keyboard("123456");

    await waitFor(() => expect(replace).toHaveBeenCalledWith("/admin"));
    expect(fetchMock.mock.calls[3][0]).toBe("/api/v1/admin/auth/totp/confirm");
    expect(JSON.parse(fetchMock.mock.calls[3][1].body)).toEqual({ challengeId: "ch-1", code: "123456" });
  });

  it("with two-factor already on, asks for the code and can switch to a recovery code", async () => {
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json({ challengeId: "ch-2", needsTotpSetup: false }))
      .mockResolvedValueOnce(json({ admin: {}, recoveryCodesLeft: 2 }));
    render(<AdminLogin />);
    await enterPassword();
    expect(await screen.findByText("Two-factor sign-in")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: /Use a recovery code/ }));
    await userEvent.type(screen.getByLabelText("Recovery code"), "k7m2p-x9q4t");
    await userEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(replace).toHaveBeenCalledWith("/admin?recoveryCodesLeft=2"));
    expect(fetchMock.mock.calls[2][0]).toBe("/api/v1/admin/auth/totp/verify");
  });

  it("explains a locked account", async () => {
    fetchMock
      .mockResolvedValueOnce(json({ token: "csrf" }))
      .mockResolvedValueOnce(json({ code: "ACCOUNT_LOCKED", title: "Locked", retryAfterSeconds: 900 }, 429));
    render(<AdminLogin />);

    await enterPassword();

    expect(await screen.findByRole("alert")).toHaveTextContent("Try again in 15 minutes");
  });
});

describe("admin helpers", () => {
  it("groups the manual key in fours", () => {
    expect(groupSecret("JBSWY3DPEHPK3PXP")).toBe("JBSW Y3DP EHPK 3PXP");
  });

  it("explains wrong codes with the attempts left", () => {
    expect(adminSignInMessage(new ApiError({ status: 400, code: "OTP_INVALID", title: "t", attemptsLeft: 2 }))).toContain("2 attempts left");
  });

  it("checks the new password before sending it", () => {
    expect(passwordProblem("short", "short")).toContain("at least 12");
    expect(passwordProblem("long enough password", "different password")).toContain("do not match");
    expect(passwordProblem("long enough password", "long enough password")).toBeNull();
  });
});
