"use client";

import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import { api, ApiError } from "@/lib/api";
import { flattenCategories, rupees, type AdminCategory, type AdminProductPage, type AdminProductRow, type BulkStatusResult } from "@/lib/admin/types";
import { mediaUrl } from "@/lib/media";
import { StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { DataTable, type Column } from "../ui/DataTable";
import { Button, Select } from "../ui/Form";
import { EmptyState } from "../ui/States";
import { useToast } from "../ui/Toasts";

const columns: Column<AdminProductRow>[] = [
  {
    key: "title",
    header: "Product",
    render: (p) => (
      <Link href={`/admin/products/${p.id}`} className="flex items-center gap-3 font-semibold hover:underline">
        {p.thumbnail ? (
          // Admin thumbnails are tiny and already sized by the worker; next/image would add nothing here.
          // eslint-disable-next-line @next/next/no-img-element
          <img src={mediaUrl(p.thumbnail)} alt="" width={40} height={50} className="h-[50px] w-10 rounded object-cover" />
        ) : (
          <span className="h-[50px] w-10 rounded bg-neutral-100" aria-hidden="true" />
        )}
        {p.title}
      </Link>
    ),
  },
  { key: "status", header: "Status", render: (p) => <StatusBadge status={p.status} label={p.status === "active" ? "Live" : undefined} /> },
  { key: "type", header: "Type", render: (p) => p.productType },
  { key: "price", header: "Price from", render: (p) => rupees(p.priceFrom), className: "whitespace-nowrap" },
  { key: "variants", header: "Sizes", render: (p) => p.variantCount },
  { key: "stock", header: "Available", render: (p) => (p.available > 0 ? p.available : <StatusBadge status="out" label="Out of stock" />) },
];

type Filters = { q: string; status: string; categoryId: string; stock: string };

function queryString(filters: Filters, cursor?: string | null) {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(filters)) {
    if (value) {
      params.set(key, value);
    }
  }

  if (cursor) {
    params.set("cursor", cursor);
  }

  return params.toString();
}

/** Products (build plan 7.2): search by title or SKU, filter by status, category and stock, bulk publish, unpublish, archive. */
export function ProductList() {
  const router = useRouter();
  const pathname = usePathname();
  const params = useSearchParams();
  const toast = useToast();
  const confirm = useConfirm();
  const filters: Filters = { q: params.get("q") ?? "", status: params.get("status") ?? "", categoryId: params.get("categoryId") ?? "", stock: params.get("stock") ?? "" };
  const key = queryString(filters);

  const [page, setPage] = useState<{ key: string; rows: AdminProductRow[]; next: string | null; total: number } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loadingMore, setLoadingMore] = useState(false);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [categories, setCategories] = useState<AdminCategory[]>([]);
  const [search, setSearch] = useState(filters.q);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    api<AdminCategory[]>("/api/v1/admin/categories").then(setCategories, () => setCategories([]));
  }, []);

  useEffect(() => {
    let active = true;
    api<AdminProductPage>(`/api/v1/admin/products?${key}`)
      .then((result) => active && setPage({ key, rows: result.items, next: result.nextCursor, total: result.total }))
      .catch((e: unknown) => active && setError(e instanceof ApiError ? e.message : "Products could not be loaded."));
    return () => {
      active = false;
    };
  }, [key, reload]);

  const rows = page?.key === key ? page.rows : null;

  const setFilter = (name: keyof Filters, value: string) => {
    setSelected(new Set());
    setError(null);
    const next = queryString({ ...filters, [name]: value });
    router.replace(next ? `${pathname}?${next}` : pathname);
  };

  const loadMore = async () => {
    if (!page?.next) {
      return;
    }

    setLoadingMore(true);
    try {
      const more = await api<AdminProductPage>(`/api/v1/admin/products?${queryString(filters, page.next)}`);
      setPage({ key, rows: [...page.rows, ...more.items], next: more.nextCursor, total: more.total });
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : "More products could not be loaded.");
    } finally {
      setLoadingMore(false);
    }
  };

  const bulk = async (action: "publish" | "unpublish" | "archive") => {
    const ids = [...selected];
    if (action !== "publish" && !(await confirm({ title: `${action === "archive" ? "Archive" : "Unpublish"} ${ids.length} products?`, message: action === "archive" ? "Archived products leave the store; find them again with the Archived filter." : "They leave the store until published again.", confirmLabel: action === "archive" ? "Archive" : "Unpublish", danger: action === "archive" }))) {
      return;
    }

    try {
      const { results } = await api<{ results: BulkStatusResult[] }>("/api/v1/admin/products/bulk-status", { method: "POST", body: { ids, action } });
      const failed = results.filter((r) => !r.ok);
      if (failed.length === 0) {
        toast.info(`${results.length} products updated.`);
      } else {
        const titles = new Map(rows?.map((r) => [r.id, r.title]));
        toast.error(`${failed.length} not changed: ${failed.map((f) => `${titles.get(f.id) ?? f.id} (${f.problems.join(" ")})`).join("; ")}`);
      }

      setSelected(new Set());
      setReload((n) => n + 1);
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : "The products could not be updated.");
    }
  };

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center gap-3">
        <h1 className="mr-auto text-2xl font-bold">Products</h1>
        <Link href="/admin/products/photos" className="rounded-md border border-line px-4 py-2 text-sm font-semibold">
          Bulk photos
        </Link>
        <Link href="/admin/products/import" className="rounded-md border border-line px-4 py-2 text-sm font-semibold">
          Import CSV
        </Link>
        <Link href="/admin/products/new" className="rounded-md bg-foreground px-4 py-2 text-sm font-semibold text-white">
          New product
        </Link>
      </div>

      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <form
          role="search"
          onSubmit={(event) => {
            event.preventDefault();
            setFilter("q", search.trim());
          }}
        >
          <label htmlFor="product-search" className="text-sm font-semibold">
            Title or SKU
          </label>
          <input id="product-search" type="search" value={search} onChange={(e) => setSearch(e.target.value)} className="mt-1 w-full rounded-md border border-line px-3 py-2 text-sm" />
        </form>
        <Select label="Status" value={filters.status} onChange={(e) => setFilter("status", e.target.value)} placeholder="Any status" options={[{ value: "draft", label: "Draft" }, { value: "active", label: "Live" }, { value: "archived", label: "Archived" }]} />
        <Select
          label="Category"
          value={filters.categoryId}
          onChange={(e) => setFilter("categoryId", e.target.value)}
          placeholder="All categories"
          options={flattenCategories(categories).map(({ category, depth }) => ({ value: category.id, label: `${"— ".repeat(depth)}${category.name}` }))}
        />
        <Select label="Stock" value={filters.stock} onChange={(e) => setFilter("stock", e.target.value)} placeholder="Any stock" options={[{ value: "in", label: "In stock" }, { value: "low", label: "Low stock" }, { value: "out", label: "Out of stock" }]} />
      </div>

      {selected.size > 0 && (
        <div role="toolbar" aria-label="Bulk actions" className="flex flex-wrap items-center gap-2 rounded-md border border-line bg-neutral-50 px-3 py-2 text-sm">
          <span className="mr-2 font-semibold">{selected.size} selected</span>
          <Button onClick={() => bulk("publish")}>Publish</Button>
          <Button onClick={() => bulk("unpublish")}>Unpublish</Button>
          <Button variant="danger" onClick={() => bulk("archive")}>
            Archive
          </Button>
        </div>
      )}

      {page?.key === key && <p className="text-sm text-muted">{page.total} products</p>}
      <DataTable
        caption="Products"
        columns={columns}
        rows={rows}
        rowKey={(p) => p.id}
        error={error}
        onRetry={() => {
          setError(null);
          setReload((n) => n + 1);
        }}
        empty={
          <EmptyState title={filters.q || filters.status || filters.categoryId || filters.stock ? "No products match" : "No products yet"}>
            <Link href="/admin/products/new" className="font-semibold underline">
              Create a product
            </Link>{" "}
            or import a CSV.
          </EmptyState>
        }
        selected={selected}
        onSelectedChange={setSelected}
        hasMore={Boolean(page?.next)}
        loadingMore={loadingMore}
        onLoadMore={loadMore}
      />
    </div>
  );
}
