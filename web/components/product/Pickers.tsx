"use client";

import type { DetailColour } from "@/lib/store/types";
import { stockNote, type SizeOption } from "@/lib/store/variants";
import { Chip } from "../ui/Chip";

/** Colour swatches; the chosen colour's name is shown and announced. */
export function ColourSwatches({ colours, selectedId, onSelect }: { colours: DetailColour[]; selectedId: string | null; onSelect: (colour: DetailColour) => void }) {
  if (colours.length === 0) {
    return null;
  }

  const selected = colours.find((c) => c.id === selectedId);
  return (
    <fieldset>
      <legend className="mb-2 text-sm">
        <span className="font-semibold uppercase">Colour</span>
        {selected && <span className="text-grey-500">: {selected.name}</span>}
      </legend>
      <div className="flex flex-wrap gap-2">
        {colours.map((colour) => (
          <button
            key={colour.id}
            type="button"
            onClick={() => onSelect(colour)}
            aria-pressed={colour.id === selectedId}
            aria-label={colour.name}
            title={colour.name}
            className={`flex h-11 w-11 items-center justify-center rounded-full border-2 ${colour.id === selectedId ? "border-ink" : "border-transparent"}`}
          >
            <span className="h-8 w-8 rounded-full border border-grey-200" style={{ backgroundColor: colour.swatchHex }} />
          </button>
        ))}
      </div>
    </fieldset>
  );
}

/** Size chips with low-stock notes and struck-through sold-out sizes (still selectable, to offer "notify me"). */
export function SizeSelector({ options, selected, onSelect, legend = "Size", action }: { options: SizeOption[]; selected: string | null; onSelect: (size: string) => void; legend?: string; action?: React.ReactNode }) {
  return (
    <fieldset>
      <div className="mb-2 flex items-center justify-between">
        <legend className="text-sm font-semibold uppercase">{legend}</legend>
        {action}
      </div>
      <div className="flex flex-wrap gap-2">
        {options.map((option) => (
          <Chip
            key={option.size}
            label={option.size}
            note={stockNote(option)}
            selected={option.size === selected}
            unavailable={option.stock === "out"}
            onClick={() => onSelect(option.size)}
            aria-label={option.stock === "out" ? `${option.size}, sold out` : option.stock === "low" && option.left ? `${option.size}, only ${option.left} left` : option.size}
          />
        ))}
      </div>
    </fieldset>
  );
}
