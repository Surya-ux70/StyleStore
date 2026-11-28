"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { api, ApiError } from "@/lib/api";
import { StatusBadge } from "../ui/Badge";
import { DataTable, type Column } from "../ui/DataTable";
import { Button, Checkbox, TextInput } from "../ui/Form";
import { Modal } from "../ui/Modal";
import { EmptyState } from "../ui/States";
import { useToast } from "../ui/Toasts";

export type InventoryRow = {
  variantId: string;
  productId: string;
  productTitle: string;
  colour: string;
  size: string;
  sku: string;
  onHand: number;
  reserved: number;
  available: number;
  lowStockThreshold: number;
  isActive: boolean;
  low: boolean;
};

type InventoryPageData = { items: InventoryRow[]; nextCursor: string | null; total: number };

export type InventoryImportReport = { applied: boolean; changed: number; unchanged: number; errors: number; lines: { line: number; sku: string; before: number | null; after: number | null; error: string | null }[] };

function problemText(e: unknown, fallback: string) {
  if (e instanceof ApiError) {
    return e.problem.errors ? Object.values(e.problem.errors)[0]?.[0] ?? e.message : e.message;
  }

  return fallback;
}

/** Inventory (build plan 7.4): every variant's stock, adjustments with a reason, low-stock thresholds, CSV export and import. */
export function InventoryPage() {
  const router = useRouter();
  const pathname = usePathname();
  const params = useSearchParams();
  const toast = useToast();
  const q = params.get("q") ?? "";
  const lowStock = params.get("lowStock") === "true";
  const key = `q=${encodeURIComponent(q)}&lowStock=${lowStock}`;

  const [page, setPage] = useState<{ key: string; data: InventoryPageData } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState(q);
  const [adjusting, setAdjusting] = useState<InventoryRow | null>(null);
  const [importing, setImporting] = useState(false);
  const [loadingMore, setLoadingMore] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    api<InventoryPageData>(`/api/v1/admin/inventory?${key}`)
      .then((data) => active && setPage({ key, data }))
      .catch((e: unknown) => active && setError(problemText(e, "Stock could not be loaded.")));
    return () => {
      active = false;
    };
  }, [key, reload]);

  const rows = page?.key === key ? page.data.items : null;
  const replaceRow = (row: InventoryRow) => setPage((p) => (p ? { ...p, data: { ...p.data, items: p.data.items.map((r) => (r.variantId === row.variantId ? row : r)) } } : p));

  const navigate = (next: { q?: string; lowStock?: boolean }) => {
    const query = new URLSearchParams();
    const nq = next.q ?? q;
    if (nq) query.set("q", nq);
    if (next.lowStock ?? lowStock) query.set("lowStock", "true");
    setError(null);
    router.replace(query.size ? `${pathname}?${query}` : pathname);
  };

  const loadMore = async () => {
    if (!page?.data.nextCursor) return;
    setLoadingMore(true);
    try {
      const more = await api<InventoryPageData>(`/api/v1/admin/inventory?${key}&cursor=${encodeURIComponent(page.data.nextCursor)}`);
      setPage({ key, data: { ...more, items: [...page.data.items, ...more.items] } });
    } catch (e) {
      toast.error(problemText(e, "More rows could not be loaded."));
    } finally {
      setLoadingMore(false);
    }
  };

  const saveThreshold = async (row: InventoryRow, value: string) => {
    const threshold = Number(value);
    if (value === "" || threshold === row.lowStockThreshold) return;
    try {
      replaceRow(await api<InventoryRow>(`/api/v1/admin/inventory/${row.variantId}`, { method: "PATCH", body: { lowStockThreshold: threshold } }));
      toast.info(`Low-stock alert for ${row.sku} set to ${threshold}.`);
    } catch (e) {
      toast.error(problemText(e, "The threshold could not be saved."));
    }
  };

  const columns: Column<InventoryRow>[] = [
    {
      key: "product",
      header: "Product",
      render: (r) => (
        <span>
          <span className="font-semibold">{r.productTitle}</span>
          <span className="block text-xs text-muted">
            {r.colour} · {r.size}
            {!r.isActive && " · switched off"}
          </span>
        </span>
      ),
    },
    { key: "sku", header: "SKU", render: (r) => <span className="font-mono text-xs">{r.sku}</span> },
    { key: "onHand", header: "On hand", render: (r) => r.onHand },
    { key: "reserved", header: "Reserved", render: (r) => r.reserved },
    {
      key: "available",
      header: "Available",
      render: (r) => (
        <span className="flex items-center gap-2">
          {r.available}
          {r.available <= 0 ? <StatusBadge status="out" label="Out" /> : r.low && <StatusBadge status="low" label="Low" />}
        </span>
      ),
    },
    {
      key: "threshold",
      header: "Alert at",
      render: (r) => (
        <input
          type="number"
          min={0}
          max={1000}
          defaultValue={r.lowStockThreshold}
          aria-label={`Low-stock alert for ${r.sku}`}
          onBlur={(e) => saveThreshold(r, e.target.value)}
          className="w-20 rounded border border-line px-2 py-1"
        />
      ),
    },
    { key: "adjust", header: "", render: (r) => <Button onClick={() => setAdjusting(r)} aria-label={`Adjust ${r.sku}`}>Adjust</Button> },
  ];

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center gap-3">
        <h1 className="mr-auto text-2xl font-bold">Inventory</h1>
        <a href="/api/v1/admin/inventory/export" className="rounded-md border border-line px-4 py-2 text-sm font-semibold" download>
          Export CSV
        </a>
        <Button onClick={() => setImporting(true)}>Import CSV</Button>
      </div>
      <div className="flex flex-wrap items-end gap-4">
        <form
          role="search"
          className="w-full max-w-sm"
          onSubmit={(e) => {
            e.preventDefault();
            navigate({ q: search.trim() });
          }}
        >
          <TextInput label="SKU or product" type="search" value={search} onChange={(e) => setSearch(e.target.value)} />
        </form>
        <Checkbox label="Low stock only" checked={lowStock} onChange={(e) => navigate({ lowStock: e.target.checked })} />
      </div>
      {page?.key === key && <p className="text-sm text-muted">{page.data.total} variants</p>}
      <DataTable
        caption="Stock by variant"
        columns={columns}
        rows={rows}
        rowKey={(r) => r.variantId}
        error={error}
        empty={<EmptyState title={lowStock ? "Nothing is low on stock" : "No variants match"} />}
        hasMore={Boolean(page?.data.nextCursor)}
        loadingMore={loadingMore}
        onLoadMore={loadMore}
      />
      {adjusting && (
        <AdjustDialog
          row={adjusting}
          onClose={() => setAdjusting(null)}
          onSaved={(row) => {
            replaceRow(row);
            setAdjusting(null);
            toast.info(`${row.sku}: ${row.onHand} on hand.`);
          }}
        />
      )}
      {importing && (
        <ImportDialog
          onClose={() => setImporting(false)}
          onApplied={() => {
            setImporting(false);
            setReload((n) => n + 1);
          }}
        />
      )}
    </div>
  );
}

function AdjustDialog({ row, onClose, onSaved }: { row: InventoryRow; onClose: () => void; onSaved: (row: InventoryRow) => void }) {
  const [mode, setMode] = useState<"set" | "delta">("set");
  const [value, setValue] = useState(String(row.onHand));
  const [reason, setReason] = useState("");
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [saving, setSaving] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setSaving(true);
    setErrors({});
    try {
      const body = mode === "set" ? { variantId: row.variantId, setOnHand: Number(value), reason } : { variantId: row.variantId, delta: Number(value), reason };
      onSaved(await api<InventoryRow>("/api/v1/admin/inventory/adjustments", { method: "POST", body }));
    } catch (e) {
      setErrors(e instanceof ApiError && e.problem.errors ? e.problem.errors : { form: [problemText(e, "The adjustment could not be saved.")] });
    } finally {
      setSaving(false);
    }
  };

  return (
    <Modal title={`Adjust ${row.productTitle} · ${row.colour} ${row.size}`} onClose={onClose}>
      <form onSubmit={submit} className="flex flex-col gap-4">
        <p className="text-sm text-muted">
          {row.onHand} on hand, {row.reserved} reserved for checkouts. On hand cannot go below what is reserved.
        </p>
        <fieldset className="flex gap-4 text-sm">
          <legend className="sr-only">Kind of change</legend>
          <label className="flex items-center gap-2">
            <input type="radio" name="mode" checked={mode === "set"} onChange={() => { setMode("set"); setValue(String(row.onHand)); }} /> Set the count
          </label>
          <label className="flex items-center gap-2">
            <input type="radio" name="mode" checked={mode === "delta"} onChange={() => { setMode("delta"); setValue(""); }} /> Add or remove
          </label>
        </fieldset>
        <TextInput
          label={mode === "set" ? "New on-hand count" : "Units to add (negative to remove)"}
          type="number"
          value={value}
          onChange={(e) => setValue(e.target.value)}
          error={errors.setOnHand?.[0] ?? errors.delta?.[0]}
        />
        <TextInput label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} error={errors.reason?.[0]} placeholder="e.g. Recount after delivery" maxLength={200} />
        {errors.form && <p role="alert" className="text-sm text-sale">{errors.form[0]}</p>}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={saving || value === "" || reason.trim().length < 3}>
            Save
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function ImportDialog({ onClose, onApplied }: { onClose: () => void; onApplied: () => void }) {
  const toast = useToast();
  const [text, setText] = useState<string | null>(null);
  const [report, setReport] = useState<InventoryImportReport | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const run = async (dryRun: boolean) => {
    if (text === null) return;
    setBusy(true);
    setProblem(null);
    try {
      const result = await api<InventoryImportReport>(`/api/v1/admin/inventory/import?dryRun=${dryRun}`, { method: "POST", raw: { body: text, contentType: "text/csv" } });
      setReport(result);
      if (result.applied) {
        toast.info(`${result.changed} stock counts updated.`);
        onApplied();
      }
    } catch (e) {
      setReport(e instanceof ApiError ? ((e.problem.body?.report as InventoryImportReport | undefined) ?? null) : null);
      setProblem(problemText(e, "The file could not be checked."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal title="Import stock counts" onClose={onClose} wide>
      <div className="flex flex-col gap-4">
        <p className="text-sm text-muted">A CSV with the header sku,on_hand. Check it first; the import changes every row or none.</p>
        <label className="text-sm font-semibold">
          CSV file
          <input
            type="file"
            accept=".csv,text/csv"
            className="ml-3"
            onChange={(e) => {
              const file = e.target.files?.[0];
              setReport(null);
              if (!file) return setText(null);
              const reader = new FileReader();
              reader.onload = () => setText(String(reader.result ?? ""));
              reader.readAsText(file);
            }}
          />
        </label>
        {problem && <p role="alert" className="text-sm text-sale">{problem}</p>}
        {report && (
          <>
            <p className="text-sm">
              {report.changed} to change, {report.unchanged} unchanged, <span className={report.errors ? "text-sale" : ""}>{report.errors} with errors</span>.
            </p>
            <div className="max-h-72 overflow-auto rounded border border-line">
              <table className="w-full text-sm">
                <caption className="sr-only">Rows of the file</caption>
                <thead className="sticky top-0 bg-neutral-50 text-left text-xs uppercase text-muted">
                  <tr>
                    <th scope="col" className="px-2 py-1">Line</th>
                    <th scope="col" className="px-2 py-1">SKU</th>
                    <th scope="col" className="px-2 py-1">Now</th>
                    <th scope="col" className="px-2 py-1">New</th>
                    <th scope="col" className="px-2 py-1">Result</th>
                  </tr>
                </thead>
                <tbody>
                  {report.lines.map((l) => (
                    <tr key={l.line} className="border-t border-line">
                      <td className="px-2 py-1">{l.line}</td>
                      <td className="px-2 py-1 font-mono text-xs">{l.sku}</td>
                      <td className="px-2 py-1">{l.before ?? "—"}</td>
                      <td className="px-2 py-1">{l.after ?? "—"}</td>
                      <td className={`px-2 py-1 ${l.error ? "text-sale" : ""}`}>{l.error ?? (l.before === l.after ? "No change" : "OK")}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
        <div className="flex justify-end gap-2">
          <Button onClick={() => run(true)} disabled={text === null || busy}>
            Check file
          </Button>
          <Button variant="primary" onClick={() => run(false)} disabled={!report || report.applied || report.errors > 0 || report.changed === 0 || busy}>
            Import
          </Button>
        </div>
      </div>
    </Modal>
  );
}
