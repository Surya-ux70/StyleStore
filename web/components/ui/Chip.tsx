import type { ButtonHTMLAttributes } from "react";

type ChipProps = Omit<ButtonHTMLAttributes<HTMLButtonElement>, "children"> & {
  label: string;
  selected?: boolean;
  /** Sold out: shown struck through, still focusable so "notify me" can be offered. */
  unavailable?: boolean;
  /** A small note under the label, e.g. "2 left". */
  note?: string;
  /** Words for screen readers only, read after the label (e.g. "sold out"); the visible text stays the start of the name. */
  srText?: string;
};

/** A toggle chip for sizes and filters. Its state is announced with aria-pressed. */
export function Chip({ label, selected = false, unavailable = false, note, srText, className = "", type = "button", ...props }: ChipProps) {
  return (
    <button
      type={type}
      aria-pressed={selected}
      className={[
        "relative inline-flex min-h-11 min-w-11 flex-col items-center justify-center border px-3 text-sm font-medium transition-colors",
        selected ? "border-ink bg-ink text-paper" : "border-grey-200 bg-paper text-ink hover:border-ink",
        unavailable ? "text-grey-500 line-through decoration-1" : "",
        className,
      ].join(" ")}
      {...props}
    >
      <span>{label}</span>
      {srText && <span className="sr-only">{srText}</span>}
      {note && " "}
      {note && <span className={`text-[10px] leading-3 font-semibold no-underline ${selected ? "text-paper" : "text-sale"}`}>{note}</span>}
    </button>
  );
}
