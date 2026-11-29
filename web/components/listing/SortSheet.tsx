"use client";

import { SORTS, type SortKey } from "@/lib/store/filters";
import { Sheet } from "../ui/Sheet";

/** The sort sheet: one choice applies at once and closes the sheet. Search results can also sort by relevance. */
export function SortSheet({ open, onClose, current, onChoose, withRelevance = false }: { open: boolean; onClose: () => void; current: SortKey; onChoose: (sort: SortKey) => void; withRelevance?: boolean }) {
  const options = withRelevance ? [{ key: "relevance" as const, label: "Relevance" }, ...SORTS] : SORTS;
  return (
    <Sheet open={open} onClose={onClose} title="Sort by">
      <div role="radiogroup" aria-label="Sort by" className="-mx-4 -my-4 flex flex-col">
        {options.map((option) => (
          <button
            key={option.key}
            type="button"
            role="radio"
            aria-checked={option.key === current}
            onClick={() => onChoose(option.key)}
            className={`flex items-center justify-between border-b border-grey-200 px-4 py-4 text-left text-sm ${option.key === current ? "font-semibold" : ""}`}
          >
            {option.label}
            {option.key === current && <span aria-hidden="true">✓</span>}
          </button>
        ))}
      </div>
    </Sheet>
  );
}
