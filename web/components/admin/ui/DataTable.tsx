"use client";

import type { ReactNode } from "react";
import { EmptyState, ErrorState, Loading } from "./States";

export type SortState = { key: string; dir: "asc" | "desc" };

export type Column<T> = {
  key: string;
  header: string;
  render: (row: T) => ReactNode;
  /** The server can sort by this column. */
  sortable?: boolean;
  className?: string;
};

type Props<T> = {
  /** Read out by screen readers ("Products"). */
  caption: string;
  columns: Column<T>[];
  /** null while the first page loads. */
  rows: T[] | null;
  rowKey: (row: T) => string;
  error?: string | null;
  onRetry?: () => void;
  empty?: ReactNode;
  /** Checkboxes for bulk actions. */
  selected?: ReadonlySet<string>;
  onSelectedChange?: (selected: Set<string>) => void;
  sort?: SortState;
  onSortChange?: (sort: SortState) => void;
  /** Cursor paging: the server says whether there is more. */
  hasMore?: boolean;
  loadingMore?: boolean;
  onLoadMore?: () => void;
};

/**
 * The admin's table: server-side paging ("Load more" with the API's cursor), sorting where the API allows it, row selection
 * for bulk actions, and loading, empty and error states.
 */
export function DataTable<T>({
  caption,
  columns,
  rows,
  rowKey,
  error,
  onRetry,
  empty,
  selected,
  onSelectedChange,
  sort,
  onSortChange,
  hasMore,
  loadingMore,
  onLoadMore,
}: Props<T>) {
  if (error && !rows?.length) {
    return <ErrorState message={error} onRetry={onRetry} />;
  }

  if (rows === null) {
    return <Loading />;
  }

  if (rows.length === 0) {
    return <>{empty ?? <EmptyState title="Nothing here yet" />}</>;
  }

  const selectable = selected !== undefined && onSelectedChange !== undefined;
  const keys = rows.map(rowKey);
  const allSelected = selectable && keys.every((k) => selected.has(k));

  const toggle = (key: string) => {
    const next = new Set(selected);
    if (next.has(key)) {
      next.delete(key);
    } else {
      next.add(key);
    }

    onSelectedChange?.(next);
  };

  return (
    <div className="flex flex-col gap-3">
      <div className="overflow-x-auto rounded-lg border border-line">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">{caption}</caption>
          <thead className="border-b border-line bg-neutral-50 text-xs uppercase tracking-wide text-muted">
            <tr>
              {selectable && (
                <th scope="col" className="w-10 px-3 py-2">
                  <input
                    type="checkbox"
                    aria-label="Select all rows"
                    checked={allSelected}
                    onChange={() => onSelectedChange(allSelected ? new Set() : new Set(keys))}
                  />
                </th>
              )}
              {columns.map((column) => {
                const active = sort?.key === column.key;
                return (
                  <th
                    key={column.key}
                    scope="col"
                    className={`px-3 py-2 font-semibold ${column.className ?? ""}`}
                    aria-sort={active ? (sort.dir === "asc" ? "ascending" : "descending") : undefined}
                  >
                    {column.sortable && onSortChange ? (
                      <button
                        type="button"
                        className="inline-flex items-center gap-1 uppercase"
                        onClick={() => onSortChange({ key: column.key, dir: active && sort.dir === "asc" ? "desc" : "asc" })}
                      >
                        {column.header}
                        <span aria-hidden="true">{active ? (sort.dir === "asc" ? "▲" : "▼") : "↕"}</span>
                      </button>
                    ) : (
                      column.header
                    )}
                  </th>
                );
              })}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const key = rowKey(row);
              return (
                <tr key={key} className="border-b border-line last:border-0">
                  {selectable && (
                    <td className="px-3 py-2">
                      <input type="checkbox" aria-label={`Select row ${key}`} checked={selected.has(key)} onChange={() => toggle(key)} />
                    </td>
                  )}
                  {columns.map((column) => (
                    <td key={column.key} className={`px-3 py-2 align-middle ${column.className ?? ""}`}>
                      {column.render(row)}
                    </td>
                  ))}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      {error && <p role="alert" className="text-sm text-sale">{error}</p>}
      {hasMore && onLoadMore && (
        <button
          type="button"
          onClick={onLoadMore}
          disabled={loadingMore}
          className="self-center rounded-md border border-line px-4 py-2 text-sm font-semibold disabled:opacity-50"
        >
          {loadingMore ? "Loading…" : "Load more"}
        </button>
      )}
    </div>
  );
}
