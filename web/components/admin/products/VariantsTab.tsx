"use client";

import { useState } from "react";
import { api, ApiError } from "@/lib/api";
import { rupees, toPaise, type AdminProduct, type AdminProductType } from "@/lib/admin/types";
import { Button } from "../ui/Form";
import { useToast } from "../ui/Toasts";

export type Cell = { colourId: string; size: string; price: string; compareAt: string; sku: string; barcode: string; isActive: boolean; onHand: string; reserved: number; exists: boolean };

const rupeeText = (paise: number | null) => (paise === null ? "" : String(paise / 100));

/** One row per colour × chosen size, filled from the saved variants. */
export function buildCells(product: AdminProduct, sizes: string[], previous: Cell[] = []): Cell[] {
  return product.colours.flatMap((colour) =>
    sizes.map((size) => {
      const kept = previous.find((c) => c.colourId === colour.id && c.size === size);
      if (kept) {
        return kept;
      }

      const saved = product.variants.find((v) => v.colourId === colour.id && v.size === size);
      return saved
        ? { colourId: colour.id, size, price: rupeeText(saved.priceMinor), compareAt: rupeeText(saved.compareAtMinor), sku: saved.sku, barcode: saved.barcode ?? "", isActive: saved.isActive, onHand: String(saved.onHand), reserved: saved.reserved, exists: true }
        : { colourId: colour.id, size, price: "", compareAt: "", sku: "", barcode: "", isActive: true, onHand: "0", reserved: 0, exists: false };
    }),
  );
}

/** The cells as PUT /admin/products/{id}/variants wants them; null with the index of the first bad price. */
export function toMatrix(cells: Cell[]): { variants: object[] } | { badRow: number } {
  const variants: object[] = [];
  for (let i = 0; i < cells.length; i++) {
    const cell = cells[i];
    const price = toPaise(cell.price);
    const compareAt = cell.compareAt.trim() ? toPaise(cell.compareAt) : null;
    const onHand = Number(cell.onHand);
    if (price === null || (cell.compareAt.trim() && compareAt === null) || !Number.isInteger(onHand) || onHand < 0) {
      return { badRow: i };
    }

    variants.push({ colourId: cell.colourId, size: cell.size, sku: cell.sku.trim() || null, priceMinor: price, compareAtMinor: compareAt, barcode: cell.barcode.trim() || null, isActive: cell.isActive, onHand });
  }

  return { variants };
}

/**
 * Sizes & prices (build plan 7.2): pick the sizes of the product type; every colour × size gets a row with price, compare-at
 * price, SKU (blank: made from the pattern), barcode, active and stock on hand. "Apply to all" fills prices in one go.
 */
export function VariantsTab({ product, type, onChange }: { product: AdminProduct; type: AdminProductType | undefined; onChange: (p: AdminProduct) => void }) {
  const toast = useToast();
  const allSizes = type?.sizes ?? [...new Set(product.variants.map((v) => v.size))];
  const savedSizes = allSizes.filter((s) => product.variants.some((v) => v.size === s && v.isActive));
  const [sizes, setSizes] = useState<string[]>(savedSizes.length > 0 ? savedSizes : allSizes);
  const [cells, setCells] = useState<Cell[]>(() => buildCells(product, savedSizes.length > 0 ? savedSizes : allSizes));
  const [allPrice, setAllPrice] = useState("");
  const [allCompare, setAllCompare] = useState("");
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [saving, setSaving] = useState(false);

  if (product.colours.length === 0) {
    return <p className="text-sm text-muted">Add a colour first (Colours & photos); then every colour gets a row per size here.</p>;
  }

  const toggleSize = (size: string, on: boolean) => {
    const next = allSizes.filter((s) => (s === size ? on : sizes.includes(s)));
    setSizes(next);
    setCells(buildCells(product, next, cells));
  };

  const update = (index: number, change: Partial<Cell>) => setCells((all) => all.map((c, i) => (i === index ? { ...c, ...change } : c)));

  const applyToAll = () => setCells((all) => all.map((c) => ({ ...c, price: allPrice || c.price, compareAt: allCompare })));

  const save = async () => {
    const matrix = toMatrix(cells);
    if ("badRow" in matrix) {
      const cell = cells[matrix.badRow];
      toast.error(`Check the price and stock of ${product.colours.find((c) => c.id === cell.colourId)?.name} ${cell.size}.`);
      return;
    }

    setSaving(true);
    setErrors({});
    try {
      const saved = await api<AdminProduct>(`/api/v1/admin/products/${product.id}/variants`, { method: "PUT", body: matrix });
      onChange(saved);
      setCells(buildCells(saved, sizes));
      toast.info("Sizes and prices saved.");
    } catch (e) {
      if (e instanceof ApiError && e.problem.errors) {
        setErrors(e.problem.errors);
        toast.error("Some rows need attention.");
      } else {
        toast.error(e instanceof ApiError ? e.message : "The sizes could not be saved.");
      }
    } finally {
      setSaving(false);
    }
  };

  const cellError = (i: number, field: string) => errors[`variants[${i}].${field}`]?.[0];
  const input = "w-full rounded border px-2 py-1 text-sm";

  return (
    <div className="flex flex-col gap-5">
      <fieldset className="flex flex-wrap items-center gap-3">
        <legend className="mb-2 text-sm font-semibold">Sizes ({type?.name ?? product.productType})</legend>
        {allSizes.map((size) => (
          <label key={size} className="flex items-center gap-1 rounded border border-line px-2 py-1 text-sm">
            <input type="checkbox" checked={sizes.includes(size)} onChange={(e) => toggleSize(size, e.target.checked)} />
            {size}
          </label>
        ))}
      </fieldset>
      <p className="text-xs text-muted">Unticked sizes that were saved before are switched off, not deleted, so past orders keep them.</p>

      <div className="flex flex-wrap items-end gap-3 rounded-md border border-line bg-neutral-50 p-3">
        <label className="text-sm">
          <span className="font-semibold">Price (₹)</span>
          <input value={allPrice} onChange={(e) => setAllPrice(e.target.value)} inputMode="decimal" className={`${input} mt-1 block w-32 border-line`} />
        </label>
        <label className="text-sm">
          <span className="font-semibold">Compare-at (₹)</span>
          <input value={allCompare} onChange={(e) => setAllCompare(e.target.value)} inputMode="decimal" className={`${input} mt-1 block w-32 border-line`} />
        </label>
        <Button onClick={applyToAll} disabled={!allPrice && !allCompare}>
          Apply to all
        </Button>
      </div>

      {errors.variants && <p role="alert" className="text-sm text-sale">{errors.variants[0]}</p>}
      <div className="overflow-x-auto rounded-lg border border-line">
        <table className="w-full text-sm">
          <caption className="sr-only">Colour and size matrix</caption>
          <thead className="bg-neutral-50 text-left text-xs uppercase text-muted">
            <tr>
              <th scope="col" className="px-2 py-2">Colour / size</th>
              <th scope="col" className="px-2 py-2">Price (₹)</th>
              <th scope="col" className="px-2 py-2">Compare-at (₹)</th>
              <th scope="col" className="px-2 py-2">SKU</th>
              <th scope="col" className="px-2 py-2">Barcode</th>
              <th scope="col" className="px-2 py-2">On hand</th>
              <th scope="col" className="px-2 py-2">Active</th>
            </tr>
          </thead>
          <tbody>
            {cells.map((cell, i) => {
              const colour = product.colours.find((c) => c.id === cell.colourId)!;
              const label = `${colour.name} ${cell.size}`;
              return (
                <tr key={`${cell.colourId}-${cell.size}`} className="border-t border-line align-top">
                  <th scope="row" className="whitespace-nowrap px-2 py-2 text-left font-semibold">
                    {label}
                    {!cell.exists && <span className="ml-2 text-xs font-normal text-muted">new</span>}
                  </th>
                  {(["price", "compareAt", "sku", "barcode", "onHand"] as const).map((field) => {
                    const apiField = { price: "priceMinor", compareAt: "compareAtMinor", sku: "sku", barcode: "barcode", onHand: "onHand" }[field];
                    const problem = cellError(i, apiField);
                    return (
                      <td key={field} className="px-2 py-2">
                        <input
                          aria-label={`${label} ${field === "compareAt" ? "compare-at price" : field === "onHand" ? "on hand" : field}`}
                          value={cell[field]}
                          onChange={(e) => update(i, { [field]: e.target.value })}
                          placeholder={field === "sku" ? "Automatic" : undefined}
                          inputMode={field === "price" || field === "compareAt" ? "decimal" : field === "onHand" ? "numeric" : undefined}
                          aria-invalid={problem ? true : undefined}
                          className={`${input} ${problem ? "border-sale" : "border-line"} ${field === "sku" ? "min-w-44 font-mono" : "min-w-20"}`}
                        />
                        {problem && <p className="mt-1 text-xs text-sale">{problem}</p>}
                        {field === "onHand" && cell.reserved > 0 && <p className="mt-1 text-xs text-muted">{cell.reserved} reserved</p>}
                        {field === "price" && cell.price && toPaise(cell.price) !== null && <p className="mt-1 text-xs text-muted">{rupees(toPaise(cell.price))}</p>}
                      </td>
                    );
                  })}
                  <td className="px-2 py-2">
                    <input type="checkbox" aria-label={`${label} active`} checked={cell.isActive} onChange={(e) => update(i, { isActive: e.target.checked })} />
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      <div className="flex justify-end">
        <Button variant="primary" onClick={save} disabled={saving || cells.length === 0}>
          {saving ? "Saving…" : "Save sizes and prices"}
        </Button>
      </div>
    </div>
  );
}
