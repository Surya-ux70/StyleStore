/** Shopper-facing formatting. Money is integer paise (INR only); dates are shown in India's time zone. */

const wholeRupees = new Intl.NumberFormat("en-IN", { maximumFractionDigits: 0 });
const withPaise = new Intl.NumberFormat("en-IN", { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** 129900 → "₹1,299"; 134950 → "₹1,349.50" (Indian digit grouping: ₹1,29,999). */
export function formatRupees(paise: number): string {
  const rupees = paise / 100;
  return `₹${paise % 100 === 0 ? wholeRupees.format(rupees) : withPaise.format(rupees)}`;
}

/** Whole percent saved against the struck-through price, rounded down so we never overstate it; null when there is no saving. */
export function percentOff(priceMinor: number, compareAtMinor: number | null | undefined): number | null {
  if (!compareAtMinor || compareAtMinor <= priceMinor || priceMinor <= 0) {
    return null;
  }

  const percent = Math.floor(((compareAtMinor - priceMinor) * 100) / compareAtMinor);
  return percent > 0 ? percent : null;
}

const dayMonth = new Intl.DateTimeFormat("en-IN", { weekday: "short", day: "numeric", month: "short", timeZone: "Asia/Kolkata" });

/** "2026-12-03" → "Thu, 3 Dec" (a calendar date from the API, shown as written). */
export function formatDeliveryDate(isoDate: string): string {
  const [year, month, day] = isoDate.split("-").map(Number);
  // Noon UTC is the same calendar day in India, so the formatter cannot slip a day.
  return dayMonth.format(new Date(Date.UTC(year, month - 1, day, 12)));
}

/** "Thu, 3 Dec" or "Thu, 3 Dec – Sat, 5 Dec". */
export function formatDeliveryRange(from: string, to: string): string {
  return from === to ? formatDeliveryDate(from) : `${formatDeliveryDate(from)} – ${formatDeliveryDate(to)}`;
}

/** "Sky Blue" → "sky-blue": how a colour appears in product URLs (/products/oxford-shirt?colour=sky-blue). */
export function colourParam(name: string): string {
  return name
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-|-$/g, "");
}

/** Plain text from Markdown (links keep their text, images and marks go), cut to <max> characters, for meta descriptions. */
export function plainText(markdown: string, max = 160): string {
  const text = markdown
    .replace(/!\[[^\]]*\]\([^)]*\)/g, "")
    .replace(/\[([^\]]*)\]\([^)]*\)/g, "$1")
    .replace(/[#>*_`~-]+/g, " ")
    .replace(/\s+/g, " ")
    .trim();
  return text.length > max ? `${text.slice(0, max - 1).trimEnd()}…` : text;
}
