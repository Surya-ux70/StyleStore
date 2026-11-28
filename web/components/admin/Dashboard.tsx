"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useCallback, useEffect, useState, type ReactNode } from "react";
import { api, ApiError } from "@/lib/api";
import { Badge } from "./ui/Badge";
import { ErrorState, Loading } from "./ui/States";

export type DashboardData = {
  lowStock: {
    count: number;
    items: { variantId: string; productId: string; productTitle: string; colour: string; size: string; sku: string; available: number; threshold: number }[];
  };
  failedJobs: { count: number; byType: { type: string; count: number }[] } | null;
  products: { draft: number; active: number };
  photos: { processing: number; failed: number };
  comingSoon: { key: string; title: string; milestone: string }[];
};

function Card({ title, children, href, linkLabel }: { title: string; children: ReactNode; href?: string; linkLabel?: string }) {
  return (
    <section aria-label={title} className="flex flex-col gap-3 rounded-lg border border-line p-5">
      <h2 className="text-sm font-semibold text-muted">{title}</h2>
      {children}
      {href && (
        <Link href={href} className="mt-auto text-sm font-semibold underline">
          {linkLabel ?? "View"}
        </Link>
      )}
    </section>
  );
}

/** The admin home: low stock and failed jobs now; orders, revenue and returns arrive with checkout and fulfilment. */
export function Dashboard() {
  const recoveryLeft = useSearchParams().get("recoveryCodesLeft");
  const [data, setData] = useState<DashboardData | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let active = true;
    api<DashboardData>("/api/v1/admin/dashboard")
      .then((result) => active && setData(result))
      .catch((e: unknown) => active && setError(e instanceof ApiError ? e.message : "The dashboard could not be loaded."));
    return () => {
      active = false;
    };
  }, [attempt]);

  const load = useCallback(() => {
    setError(null);
    setAttempt((n) => n + 1);
  }, []);

  return (
    <div className="flex flex-col gap-6">
      <h1 className="text-2xl font-bold">Dashboard</h1>
      {recoveryLeft !== null && Number(recoveryLeft) <= 3 && (
        <p role="alert" className="rounded-md border border-sale p-3 text-sm text-sale">
          You signed in with a recovery code and have {recoveryLeft} left. Ask an owner to reset your two-factor sign-in to get new ones.
        </p>
      )}
      {error && <ErrorState message={error} onRetry={load} />}
      {!data && !error && <Loading />}
      {data && (
        <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
          <Card title="Low-stock variants" href="/admin/inventory?lowStock=true" linkLabel="Open inventory">
            <p className="text-3xl font-bold">{data.lowStock.count}</p>
            {data.lowStock.items.length > 0 && (
              <ul className="flex flex-col gap-1 text-sm">
                {data.lowStock.items.map((item) => (
                  <li key={item.variantId} className="flex justify-between gap-2">
                    <span className="truncate">
                      {item.productTitle} · {item.colour} {item.size}
                    </span>
                    <Badge tone={item.available <= 0 ? "bad" : "warn"}>{item.available <= 0 ? "Out" : `${item.available} left`}</Badge>
                  </li>
                ))}
              </ul>
            )}
          </Card>
          {data.failedJobs && (
            <Card title="Failed jobs">
              <p className={`text-3xl font-bold ${data.failedJobs.count > 0 ? "text-sale" : ""}`}>{data.failedJobs.count}</p>
              {data.failedJobs.byType.length > 0 ? (
                <ul className="text-sm">
                  {data.failedJobs.byType.map((t) => (
                    <li key={t.type}>
                      {t.type}: {t.count}
                    </li>
                  ))}
                </ul>
              ) : (
                <p className="text-sm text-muted">Background work is running smoothly.</p>
              )}
            </Card>
          )}
          <Card title="Products" href="/admin/products?status=draft" linkLabel="See drafts">
            <p className="text-sm">
              <strong className="text-3xl">{data.products.active}</strong> live · {data.products.draft} drafts
            </p>
          </Card>
          <Card title="Photos" href="/admin/media" linkLabel="Open media">
            <p className="text-sm">
              {data.photos.processing} processing · <span className={data.photos.failed > 0 ? "text-sale" : ""}>{data.photos.failed} failed</span>
            </p>
          </Card>
          {data.comingSoon.map((card) => (
            <Card key={card.key} title={card.title}>
              <p className="text-sm text-muted">Arrives in {card.milestone}.</p>
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}
