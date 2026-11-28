"use client";

import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { firstProblem } from "@/lib/admin/errors";
import { Button, TextInput } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

export type AuditEntry = { id: number; actor: string; actorEmail: string | null; action: string; entity: string; entityId: string | null; before: unknown; after: unknown; createdAt: string };

type Filters = { actor: string; action: string; entity: string; entityId: string; from: string; to: string };

const empty: Filters = { actor: "", action: "", entity: "", entityId: "", from: "", to: "" };

/** Query string for GET /admin/audit-log; dates are whole days in the browser's time zone (to is inclusive). */
export function auditQuery(filters: Filters, cursor?: number | null): string {
  const params = new URLSearchParams({ limit: "50" });
  for (const key of ["actor", "action", "entity", "entityId"] as const) {
    if (filters[key].trim()) params.set(key, filters[key].trim());
  }

  if (filters.from) params.set("from", new Date(`${filters.from}T00:00`).toISOString());
  if (filters.to) {
    const end = new Date(`${filters.to}T00:00`);
    end.setDate(end.getDate() + 1);
    params.set("to", end.toISOString());
  }

  if (cursor) params.set("cursor", String(cursor));
  return params.toString();
}

/** Top-level fields that differ between before and after, for the summary line. */
export function changedFields(before: unknown, after: unknown): string[] {
  const b = (before && typeof before === "object" ? before : {}) as Record<string, unknown>;
  const a = (after && typeof after === "object" ? after : {}) as Record<string, unknown>;
  return [...new Set([...Object.keys(b), ...Object.keys(a)])].filter((k) => JSON.stringify(b[k]) !== JSON.stringify(a[k]));
}

/** The audit log (owner only): every admin change, newest first, with who, what and the values before and after. */
export function AuditLogPage() {
  const toast = useToast();
  const [draft, setDraft] = useState<Filters>(empty);
  const [filters, setFilters] = useState<Filters>(empty);
  const [page, setPage] = useState<{ query: string; items: AuditEntry[]; next: string | null } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<number | null>(null);
  const query = auditQuery(filters);

  useEffect(() => {
    let active = true;
    api<{ items: AuditEntry[]; nextCursor: string | null }>(`/api/v1/admin/audit-log?${query}`)
      .then((r) => active && setPage({ query, items: r.items, next: r.nextCursor }))
      .catch((e: unknown) => active && setError(firstProblem(e, "The audit log could not be loaded.")));
    return () => {
      active = false;
    };
  }, [query]);

  const items = page?.query === query ? page.items : null;

  const apply = (event: FormEvent) => {
    event.preventDefault();
    setError(null);
    setFilters(draft);
  };

  const more = async () => {
    if (!page?.next) return;
    try {
      const r = await api<{ items: AuditEntry[]; nextCursor: string | null }>(`/api/v1/admin/audit-log?${auditQuery(filters, Number(page.next))}`);
      setPage({ query, items: [...page.items, ...r.items], next: r.nextCursor });
    } catch (e) {
      toast.error(firstProblem(e, "More entries could not be loaded."));
    }
  };

  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">Audit log</h1>
      <form onSubmit={apply} className="grid gap-3 sm:grid-cols-3 lg:grid-cols-6">
        <TextInput label="Who (email)" value={draft.actor} onChange={(e) => setDraft({ ...draft, actor: e.target.value })} />
        <TextInput label="Action" value={draft.action} onChange={(e) => setDraft({ ...draft, action: e.target.value })} placeholder="product.published" />
        <TextInput label="Entity" value={draft.entity} onChange={(e) => setDraft({ ...draft, entity: e.target.value })} placeholder="product" />
        <TextInput label="Entity id" value={draft.entityId} onChange={(e) => setDraft({ ...draft, entityId: e.target.value })} />
        <TextInput label="From" type="date" value={draft.from} onChange={(e) => setDraft({ ...draft, from: e.target.value })} />
        <TextInput label="To" type="date" value={draft.to} onChange={(e) => setDraft({ ...draft, to: e.target.value })} />
        <div className="flex gap-2 sm:col-span-3 lg:col-span-6">
          <Button type="submit" variant="primary">
            Filter
          </Button>
          <Button onClick={() => { setDraft(empty); setFilters(empty); }}>Clear</Button>
        </div>
      </form>

      {error && <ErrorState message={error} />}
      {!items && !error && <Loading />}
      {items && items.length === 0 && <EmptyState title="No entries match" />}
      {items && items.length > 0 && (
        <ol aria-label="Audit entries" className="flex flex-col divide-y divide-line rounded-lg border border-line">
          {items.map((entry) => {
            const changed = changedFields(entry.before, entry.after);
            return (
              <li key={entry.id} className="px-4 py-3 text-sm">
                <button type="button" className="flex w-full flex-wrap items-baseline gap-x-3 text-left" aria-expanded={open === entry.id} onClick={() => setOpen(open === entry.id ? null : entry.id)}>
                  <time dateTime={entry.createdAt} className="w-44 text-muted">
                    {new Date(entry.createdAt).toLocaleString()}
                  </time>
                  <span className="font-mono text-xs">{entry.action}</span>
                  <span>
                    {entry.entity}
                    {entry.entityId && <span className="font-mono text-xs text-muted"> {entry.entityId}</span>}
                  </span>
                  <span className="ml-auto">{entry.actorEmail ?? entry.actor}</span>
                </button>
                {changed.length > 0 && open !== entry.id && <p className="mt-1 text-xs text-muted">Changed: {changed.join(", ")}</p>}
                {open === entry.id && (
                  <div className="mt-2 grid gap-3 md:grid-cols-2">
                    <div>
                      <p className="text-xs font-semibold uppercase text-muted">Before</p>
                      <pre className="max-h-80 overflow-auto rounded bg-neutral-50 p-2 text-xs">{entry.before === null || entry.before === undefined ? "—" : JSON.stringify(entry.before, null, 2)}</pre>
                    </div>
                    <div>
                      <p className="text-xs font-semibold uppercase text-muted">After</p>
                      <pre className="max-h-80 overflow-auto rounded bg-neutral-50 p-2 text-xs">{entry.after === null || entry.after === undefined ? "—" : JSON.stringify(entry.after, null, 2)}</pre>
                    </div>
                  </div>
                )}
              </li>
            );
          })}
        </ol>
      )}
      {page?.next && page.query === query && (
        <button type="button" onClick={more} className="self-center rounded-md border border-line px-4 py-2 text-sm font-semibold">
          Load more
        </button>
      )}
    </div>
  );
}
