"use client";

import { useCallback, useEffect, useState } from "react";
import { api, ApiError } from "@/lib/api";
import type { MediaState } from "@/lib/admin/types";
import { ACCEPTED_TYPES, MAX_BYTES, uploadPhotos, type UploadProgress, type UploadTarget } from "@/lib/admin/upload";
import { variantUrl } from "@/lib/media";
import { StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Dropzone } from "../ui/Dropzone";
import { Button, Select } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";
import { useMediaPoll } from "./useMediaPoll";

export type Purpose = "product" | "banner" | "look" | "article";

const PURPOSES: { id: Purpose; label: string; note: string }[] = [
  { id: "banner", label: "Banners", note: "Homepage and campaign banners. Desktop banners are cropped to 16:9, mobile ones to 4:5." },
  { id: "article", label: "Articles", note: "Style-guide images, cropped to 16:9." },
  { id: "look", label: "Looks", note: "Look photos, cropped to 4:5." },
  { id: "product", label: "Product photos", note: "Upload product photos from the product's Colours & photos tab." },
];

function problemText(e: unknown, fallback: string) {
  return e instanceof ApiError ? (e.problem.errors ? Object.values(e.problem.errors)[0]?.[0] ?? e.message : e.message) : fallback;
}

/** Media library (build plan 7.5): every processed photo by purpose; upload banners, look and article images. */
export function MediaLibrary() {
  const toast = useToast();
  const [purpose, setPurpose] = useState<Purpose>("banner");
  const [crop, setCrop] = useState<"desktop" | "mobile">("desktop");
  const [items, setItems] = useState<{ purpose: Purpose; list: MediaState[] } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [uploads, setUploads] = useState<UploadProgress[]>([]);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    api<{ items: MediaState[] }>(`/api/v1/admin/media?purpose=${purpose}&limit=200`)
      .then(({ items: list }) => active && setItems({ purpose, list }))
      .catch((e: unknown) => active && setError(problemText(e, "The library could not be loaded.")));
    return () => {
      active = false;
    };
  }, [purpose, reload]);

  const list = items?.purpose === purpose ? items.list : null;
  const merge = useCallback((changed: MediaState[]) => {
    const byId = new Map(changed.map((m) => [m.id, m]));
    setItems((current) => (current ? { ...current, list: current.list.map((m) => byId.get(m.id) ?? m) } : current));
  }, []);
  useMediaPoll(list ?? [], merge);

  const upload = async (files: File[]) => {
    const target: UploadTarget = { purpose: purpose === "product" ? "banner" : purpose, ...(purpose === "banner" ? { crop } : {}), kind: purpose === "look" ? "lookbook" : "packshot" };
    const ids = await uploadPhotos(files, target, setUploads);
    if (ids.length > 0) {
      setReload((n) => n + 1);
      setUploads((all) => all.filter((u) => u.error));
      toast.info(`${ids.length} uploaded; processing now.`);
    }
  };

  const current = PURPOSES.find((p) => p.id === purpose)!;

  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">Media</h1>
      <div role="tablist" aria-label="Kind of photo" className="flex flex-wrap gap-1 border-b border-line">
        {PURPOSES.map((p) => (
          <button
            key={p.id}
            type="button"
            role="tab"
            aria-selected={purpose === p.id}
            onClick={() => {
              setError(null);
              setPurpose(p.id);
            }}
            className={`-mb-px border-b-2 px-4 py-2 text-sm font-semibold ${purpose === p.id ? "border-foreground" : "border-transparent text-muted"}`}
          >
            {p.label}
          </button>
        ))}
      </div>
      <p className="text-sm text-muted">{current.note}</p>

      {purpose !== "product" && (
        <div className="flex flex-col gap-3">
          {purpose === "banner" && (
            <div className="max-w-xs">
              <Select label="Banner for" value={crop} onChange={(e) => setCrop(e.target.value as "desktop" | "mobile")} options={[{ value: "desktop", label: "Desktop (16:9)" }, { value: "mobile", label: "Mobile (4:5)" }]} />
            </div>
          )}
          <Dropzone label={`Upload ${current.label.toLowerCase()}`} accept={ACCEPTED_TYPES} maxBytes={MAX_BYTES} onFiles={upload} onReject={(m) => toast.error(m.join(" "))} />
          {uploads.length > 0 && (
            <ul aria-label="Uploads" className="flex flex-col gap-1 text-sm">
              {uploads.map((u, i) => (
                <li key={`${u.file.name}-${i}`} className="flex items-center gap-3">
                  <span className="w-48 truncate">{u.file.name}</span>
                  {u.error ? <span className="text-sale">{u.error}</span> : <progress max={100} value={u.percent} aria-label={`${u.file.name} upload`} className="h-2 flex-1" />}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      {error && <ErrorState message={error} onRetry={() => { setError(null); setReload((n) => n + 1); }} />}
      {!list && !error && <Loading />}
      {list && list.length === 0 && <EmptyState title="No photos here yet" />}
      {list && list.length > 0 && (
        <ul className="grid grid-cols-2 gap-4 sm:grid-cols-3 lg:grid-cols-5">
          {list.map((item) => (
            <MediaCard key={item.id} item={item} onChange={(m) => merge([m])} onDeleted={() => setItems((c) => (c ? { ...c, list: c.list.filter((m) => m.id !== item.id) } : c))} />
          ))}
        </ul>
      )}
    </div>
  );
}

function MediaCard({ item, onChange, onDeleted }: { item: MediaState; onChange: (m: MediaState) => void; onDeleted: () => void }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [alt, setAlt] = useState(item.alt);
  const src = variantUrl(item.variantKeys, "thumb");

  const call = async (path: string, method: "PATCH" | "POST" | "DELETE", body?: unknown) => {
    try {
      const result = await api<MediaState>(path, { method, body });
      return result;
    } catch (e) {
      toast.error(problemText(e, "That did not work."));
      return null;
    }
  };

  return (
    <li className="flex flex-col gap-2 rounded-md border border-line p-2 text-xs">
      <div className={`overflow-hidden rounded bg-neutral-100 ${item.crop === "desktop" || item.purpose === "article" ? "aspect-video" : "aspect-[4/5]"}`}>
        {/* Library thumbnails are pre-sized by the worker. */}
        {/* eslint-disable-next-line @next/next/no-img-element */}
        {src && <img src={src} alt={item.alt} className="h-full w-full object-cover" />}
      </div>
      <div className="flex flex-wrap items-center gap-1">
        {item.status !== "ready" && <StatusBadge status={item.status} />}
        {item.crop && <span className="text-muted">{item.crop}</span>}
        <span className="truncate text-muted" title={item.fileName ?? undefined}>
          {item.fileName}
        </span>
      </div>
      {item.status === "failed" && (
        <>
          <p className="text-sale">{item.failureReason}</p>
          <Button onClick={async () => { const m = await call(`/api/v1/admin/media/${item.id}/retry`, "POST"); if (m) onChange(m); }}>Retry</Button>
        </>
      )}
      <label>
        <span className="font-semibold">Alt text</span>
        <input
          value={alt}
          onChange={(e) => setAlt(e.target.value)}
          onBlur={async () => {
            if (alt === item.alt) return;
            const m = await call(`/api/v1/admin/media/${item.id}`, "PATCH", { alt });
            if (m) onChange(m);
          }}
          className="mt-1 w-full rounded border border-line px-2 py-1"
        />
      </label>
      <button
        type="button"
        className="text-left text-sale underline"
        onClick={async () => {
          if (!(await confirm({ title: "Delete this photo?", message: "Pages that still use it will show a missing image until you pick another.", confirmLabel: "Delete", danger: true }))) return;
          if (await call(`/api/v1/admin/media/${item.id}`, "DELETE")) onDeleted();
        }}
      >
        Delete
      </button>
    </li>
  );
}
