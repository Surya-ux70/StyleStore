"use client";

import type { SizeChart } from "@/lib/store/types";
import { Sheet } from "../ui/Sheet";

/** "chest_cm" → "Chest (cm)", "length_in" → "Length (in)". */
export function measurementLabel(key: string): string {
  const match = /^(.*?)_(cm|in|mm)$/.exec(key);
  const name = (match ? match[1] : key).replace(/_/g, " ");
  return `${name.charAt(0).toUpperCase()}${name.slice(1)}${match ? ` (${match[2]})` : ""}`;
}

/** The size guide sheet: the product's size chart as a table, in the product's size order, and how the model wears it. */
export function SizeGuide({ open, onClose, chart, sizes, modelInfo }: { open: boolean; onClose: () => void; chart: SizeChart; sizes: string[]; modelInfo: string | null }) {
  const rows = sizes.filter((s) => chart.measurements[s]);
  const columns = [...new Set(rows.flatMap((s) => Object.keys(chart.measurements[s])))];
  return (
    <Sheet open={open} onClose={onClose} title="Size guide">
      <p className="mb-3 text-sm text-grey-500">{chart.name}. Garment measurements.</p>
      <div className="overflow-x-auto">
        <table className="w-full border-collapse text-sm">
          <caption className="sr-only">Measurements by size</caption>
          <thead>
            <tr className="border-b border-ink">
              <th scope="col" className="py-2 pr-4 text-left font-semibold">
                Size
              </th>
              {columns.map((c) => (
                <th key={c} scope="col" className="py-2 pr-4 text-left font-semibold">
                  {measurementLabel(c)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((size) => (
              <tr key={size} className="border-b border-grey-200">
                <th scope="row" className="py-2 pr-4 text-left font-semibold">
                  {size}
                </th>
                {columns.map((c) => (
                  <td key={c} className="py-2 pr-4">
                    {chart.measurements[size][c] ?? "—"}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {modelInfo && <p className="mt-4 text-sm">{modelInfo}.</p>}
    </Sheet>
  );
}
