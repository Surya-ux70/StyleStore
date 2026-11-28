"use client";

import Link from "next/link";
import { useState } from "react";
import { api, ApiError } from "@/lib/api";
import { Button } from "../ui/Form";
import { useToast } from "../ui/Toasts";

export type ImportReport = {
  applied: boolean;
  products: number;
  variants: number;
  errors: number;
  lines: { line: number; title: string; colour: string; size: string; sku: string | null; error: string | null }[];
  productIds: string[];
};

const TEMPLATE =
  "title,category,colour,size,price,stock,sku,product_type,compare_at,colour_hex,fit,material,tags\n" +
  "Oxford Shirt,shirts,Navy,M,1299,5,,shirt,1599,,Regular,Oxford cotton,office|formal\n" +
  "Oxford Shirt,shirts,Navy,L,1299,3,,shirt,1599,,,,\n";

function readText(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result ?? ""));
    reader.onerror = () => reject(reader.error);
    reader.readAsText(file);
  });
}

/** Bulk product import (build plan 7.3): pick a CSV, check every row (dry run), then import all of it as drafts. */
export function ProductImport() {
  const toast = useToast();
  const [file, setFile] = useState<{ name: string; text: string } | null>(null);
  const [report, setReport] = useState<ImportReport | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const run = async (dryRun: boolean) => {
    if (!file) {
      return;
    }

    setBusy(true);
    setProblem(null);
    try {
      const result = await api<ImportReport>(`/api/v1/admin/products/import?dryRun=${dryRun}`, { method: "POST", raw: { body: file.text, contentType: "text/csv" } });
      setReport(result);
      if (result.applied) {
        toast.info(`Imported ${result.products} products as drafts.`);
      }
    } catch (e) {
      if (e instanceof ApiError) {
        setReport((e.problem.body?.report as ImportReport | undefined) ?? null);
        setProblem(e.problem.errors?.file?.[0] ?? e.message);
      } else {
        setProblem("The file could not be checked.");
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex max-w-5xl flex-col gap-5">
      <Link href="/admin/products" className="text-sm text-muted hover:underline">
        ← Products
      </Link>
      <h1 className="text-2xl font-bold">Import products from CSV</h1>
      <p className="text-sm text-muted">
        One row per colour and size. Rows with the same title become one product, created as a draft. Required columns: title, category, colour, size, price (₹), stock. Optional: sku, product_type, compare_at, colour_hex, description, tags (separated by |) and attribute columns such as fit and material.{" "}
        <a href={`data:text/csv;charset=utf-8,${encodeURIComponent(TEMPLATE)}`} download="products-template.csv" className="font-semibold underline">
          Download a template
        </a>
        .
      </p>

      <div className="flex flex-wrap items-center gap-3">
        <label className="text-sm font-semibold">
          CSV file
          <input
            type="file"
            accept=".csv,text/csv"
            className="ml-3 text-sm"
            onChange={async (e) => {
              const picked = e.target.files?.[0];
              setReport(null);
              setProblem(null);
              setFile(picked ? { name: picked.name, text: await readText(picked) } : null);
            }}
          />
        </label>
        <Button onClick={() => run(true)} disabled={!file || busy}>
          {busy ? "Checking…" : "Check file"}
        </Button>
        {report && !report.applied && report.errors === 0 && (
          <Button variant="primary" onClick={() => run(false)} disabled={busy}>
            Import {report.products} products
          </Button>
        )}
      </div>

      {problem && (
        <p role="alert" className="rounded-md border border-sale p-3 text-sm text-sale">
          {problem}
        </p>
      )}

      {report && (
        <section aria-label="Import report" className="flex flex-col gap-3">
          <p className="text-sm">
            {report.applied ? "Imported" : "Found"} <strong>{report.products}</strong> products with <strong>{report.variants}</strong> sizes.{" "}
            {report.errors > 0 ? <span className="text-sale">{report.errors} rows need fixing; nothing is imported until every row is right.</span> : !report.applied && "Every row is fine."}
            {report.applied && (
              <>
                {" "}
                <Link href="/admin/products?status=draft" className="font-semibold underline">
                  See the drafts
                </Link>{" "}
                and add photos.
              </>
            )}
          </p>
          <div className="max-h-[60vh] overflow-auto rounded-lg border border-line">
            <table className="w-full text-sm">
              <caption className="sr-only">Rows of the file</caption>
              <thead className="sticky top-0 bg-neutral-50 text-left text-xs uppercase text-muted">
                <tr>
                  <th scope="col" className="px-3 py-2">Line</th>
                  <th scope="col" className="px-3 py-2">Product</th>
                  <th scope="col" className="px-3 py-2">Colour</th>
                  <th scope="col" className="px-3 py-2">Size</th>
                  <th scope="col" className="px-3 py-2">SKU</th>
                  <th scope="col" className="px-3 py-2">Result</th>
                </tr>
              </thead>
              <tbody>
                {report.lines.map((line) => (
                  <tr key={line.line} className={`border-t border-line ${line.error ? "bg-red-50" : ""}`}>
                    <td className="px-3 py-2">{line.line}</td>
                    <td className="px-3 py-2">{line.title}</td>
                    <td className="px-3 py-2">{line.colour}</td>
                    <td className="px-3 py-2">{line.size}</td>
                    <td className="px-3 py-2 font-mono text-xs">{line.sku ?? "automatic"}</td>
                    <td className={`px-3 py-2 ${line.error ? "text-sale" : "text-green-800"}`}>{line.error ?? "OK"}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </div>
  );
}
