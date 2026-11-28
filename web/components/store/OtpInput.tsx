"use client";

import { useRef } from "react";
import { CODE_LENGTH, clearDigit, placeDigits } from "@/lib/otp";

type Props = {
  value: string;
  onChange: (value: string) => void;
  disabled?: boolean;
  autoFocus?: boolean;
  label?: string;
};

/**
 * Six boxes, one digit each. Typing moves to the next box, Backspace on an empty box goes back, and pasting a whole code
 * (or letting the phone fill it from the SMS, via autocomplete="one-time-code") fills every box at once.
 */
export function OtpInput({ value, onChange, disabled, autoFocus, label = "Code" }: Props) {
  const boxes = useRef<Array<HTMLInputElement | null>>([]);

  function put(index: number, typed: string) {
    const next = placeDigits(value, index, typed);
    onChange(next.value);
    boxes.current[next.focus]?.focus();
  }

  return (
    <div role="group" aria-label={label} className="flex justify-between gap-2">
      {Array.from({ length: CODE_LENGTH }, (_, index) => (
        <input
          key={index}
          ref={(element) => {
            boxes.current[index] = element;
          }}
          aria-label={`${label} digit ${index + 1} of ${CODE_LENGTH}`}
          inputMode="numeric"
          autoComplete={index === 0 ? "one-time-code" : "off"}
          maxLength={CODE_LENGTH}
          autoFocus={autoFocus && index === 0}
          disabled={disabled}
          value={value[index]?.trim() ?? ""}
          onChange={(event) => put(index, event.target.value.replace(value[index] ?? "", "") || event.target.value)}
          onPaste={(event) => {
            event.preventDefault();
            put(index, event.clipboardData.getData("text"));
          }}
          onKeyDown={(event) => {
            if (event.key === "Backspace" && !(value[index] ?? "").trim() && index > 0) {
              event.preventDefault();
              onChange(clearDigit(value, index - 1));
              boxes.current[index - 1]?.focus();
            } else if (event.key === "ArrowLeft" && index > 0) {
              boxes.current[index - 1]?.focus();
            } else if (event.key === "ArrowRight" && index < CODE_LENGTH - 1) {
              boxes.current[index + 1]?.focus();
            }
          }}
          className="h-12 w-11 rounded-md border border-line text-center text-xl font-semibold tabular-nums focus:border-foreground disabled:opacity-50"
        />
      ))}
    </div>
  );
}
