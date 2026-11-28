/** Helpers for one-digit-per-box code inputs (customer OTP and admin authenticator codes). */

export const CODE_LENGTH = 6;

export function digitsOnly(text: string): string {
  return text.replace(/\D/g, "");
}

/**
 * Puts typed or pasted digits into the boxes starting at `index`, replacing what was there. Returns the new value and the
 * index of the box that should get focus next (the one after the last digit placed, or the last box).
 */
export function placeDigits(value: string, index: number, typed: string, length = CODE_LENGTH): { value: string; focus: number } {
  const digits = digitsOnly(typed);
  if (!digits) {
    return { value, focus: index };
  }

  const boxes = value.padEnd(length, " ").slice(0, length).split("");
  // A full code pasted into any box fills from the start: that is what people mean when they paste an SMS code.
  const start = digits.length >= length ? 0 : index;
  const placed = digits.slice(0, length - start);
  for (let i = 0; i < placed.length; i++) {
    boxes[start + i] = placed[i];
  }

  return { value: boxes.join("").trimEnd(), focus: Math.min(start + placed.length, length - 1) };
}

/** Clears the box at `index`; returns the new value. */
export function clearDigit(value: string, index: number, length = CODE_LENGTH): string {
  const boxes = value.padEnd(length, " ").slice(0, length).split("");
  boxes[index] = " ";
  return boxes.join("").trimEnd();
}

export function isComplete(value: string, length = CODE_LENGTH): boolean {
  return value.length === length && /^\d+$/.test(value);
}
