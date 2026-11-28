import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { OtpInput } from "./OtpInput";

function Harness({ onValue }: { onValue?: (value: string) => void }) {
  const [value, setValue] = useState("");
  return (
    <OtpInput
      value={value}
      label="Code"
      onChange={(next) => {
        setValue(next);
        onValue?.(next);
      }}
    />
  );
}

const box = (n: number) => screen.getByLabelText(`Code digit ${n} of 6`);

describe("OtpInput", () => {
  it("moves to the next box as digits are typed", async () => {
    render(<Harness />);

    await userEvent.click(box(1));
    await userEvent.keyboard("482");

    expect(box(1)).toHaveValue("4");
    expect(box(2)).toHaveValue("8");
    expect(box(3)).toHaveValue("2");
    expect(box(4)).toHaveFocus();
  });

  it("fills every box when a code is pasted", () => {
    const values: string[] = [];
    render(<Harness onValue={(v) => values.push(v)} />);

    fireEvent.paste(box(3), { clipboardData: { getData: () => "Your code: 482913" } });

    expect(values.at(-1)).toBe("482913");
    expect(box(6)).toHaveValue("3");
  });

  it("goes back with Backspace on an empty box", async () => {
    render(<Harness />);
    await userEvent.click(box(1));
    await userEvent.keyboard("48");

    await userEvent.keyboard("{Backspace}");

    expect(box(2)).toHaveValue("");
    expect(box(2)).toHaveFocus();
  });

  it("ignores letters", async () => {
    render(<Harness />);
    await userEvent.click(box(1));

    await userEvent.keyboard("a");

    expect(box(1)).toHaveValue("");
  });

  it("lets the phone fill the code from the SMS", () => {
    render(<Harness />);

    expect(box(1)).toHaveAttribute("autocomplete", "one-time-code");
    expect(box(1)).toHaveAttribute("inputmode", "numeric");
  });
});
