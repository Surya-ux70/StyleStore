/**
 * Indian mobile numbers, the same rules as the API (PhoneNumber.TryNormalise): ten digits starting 6-9, optionally written
 * with +91, 91 or a leading 0, spaces, dashes or brackets. The API has the final say; this only gives instant feedback.
 */
export function normaliseIndianMobile(input: string): string | null {
  const text = input.trim();
  if (!text || text.length > 30 || /[^0-9 \-()+]/.test(text)) {
    return null;
  }

  const hasPlus = text.startsWith("+");
  if ((text.match(/\+/g) ?? []).length > (hasPlus ? 1 : 0)) {
    return null;
  }

  const digits = text.replace(/\D/g, "");
  let national = "";
  if (digits.length === 10 && !hasPlus) {
    national = digits;
  } else if (digits.length === 11 && digits.startsWith("0") && !hasPlus) {
    national = digits.slice(1);
  } else if (digits.length === 12 && digits.startsWith("91")) {
    national = digits.slice(2);
  }

  return /^[6-9]\d{9}$/.test(national) ? `+91${national}` : null;
}

/** "+919876543210" → "+91 98765 43210". */
export function formatIndianMobile(e164: string): string {
  const national = e164.replace(/^\+91/, "");
  return national.length === 10 ? `+91 ${national.slice(0, 5)} ${national.slice(5)}` : e164;
}
