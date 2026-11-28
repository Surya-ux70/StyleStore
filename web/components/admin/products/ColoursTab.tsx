"use client";

import { closestCenter, DndContext, KeyboardSensor, PointerSensor, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { arrayMove, rectSortingStrategy, SortableContext, sortableKeyboardCoordinates, useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { useEffect, useState, type FormEvent } from "react";
import { api, ApiError } from "@/lib/api";
import type { AdminColour, AdminMedia, AdminProduct, MediaState } from "@/lib/admin/types";
import { ACCEPTED_TYPES, MAX_BYTES, uploadPhotos, type UploadProgress } from "@/lib/admin/upload";
import { variantUrl } from "@/lib/media";
import { StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Dropzone } from "../ui/Dropzone";
import { Button, TextInput } from "../ui/Form";
import { useToast } from "../ui/Toasts";

export const POLL_MS = 2000;
const KINDS = ["packshot", "model", "detail", "lookbook"];

function message(e: unknown, fallback: string) {
  if (e instanceof ApiError) {
    return e.problem.errors ? Object.values(e.problem.errors)[0]?.[0] ?? e.message : e.message;
  }

  return fallback;
}

/** Colours and their photos: add, rename and remove colours; upload, reorder (drag or keyboard), describe and remove photos. */
export function ColoursTab({ product, onChange, onRefresh }: { product: AdminProduct; onChange: (product: AdminProduct) => void; onRefresh: () => Promise<void> }) {
  const toast = useToast();
  const [name, setName] = useState("");
  const [hex, setHex] = useState("#000000");
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  // While the worker is processing photos, ask for their state every 2 seconds and fold it into the product.
  const pending = product.media.filter((m) => m.status === "processing").map((m) => m.id);
  const pendingKey = pending.join(",");
  useEffect(() => {
    if (!pendingKey) {
      return;
    }

    const timer = setInterval(async () => {
      try {
        const { items } = await api<{ items: MediaState[] }>(`/api/v1/admin/media?ids=${pendingKey}`);
        const byId = new Map(items.map((m) => [m.id, m]));
        if (items.some((m) => m.status !== "processing")) {
          onChange({ ...product, media: product.media.map((m) => (byId.has(m.id) ? { ...m, ...byId.get(m.id)! } : m)) });
        }
      } catch {
        // Try again on the next tick.
      }
    }, POLL_MS);
    return () => clearInterval(timer);
  }, [pendingKey, product, onChange]);

  const addColour = async (event: FormEvent) => {
    event.preventDefault();
    setErrors({});
    try {
      onChange(await api<AdminProduct>(`/api/v1/admin/products/${product.id}/colours`, { method: "POST", body: { name: name.trim(), swatchHex: hex } }));
      setName("");
      toast.info("Colour added.");
    } catch (e) {
      if (e instanceof ApiError && e.problem.errors) {
        setErrors(e.problem.errors);
      } else {
        toast.error(message(e, "The colour could not be added."));
      }
    }
  };

  const loose = product.media.filter((m) => m.colourId === null && m.status !== "deleted");

  return (
    <div className="flex flex-col gap-6">
      {product.colours.length === 0 && <p className="text-sm text-muted">Add the colours this product comes in; each colour gets its own photos.</p>}
      {product.colours.map((colour) => (
        <ColourSection key={colour.id} product={product} colour={colour} onChange={onChange} onRefresh={onRefresh} />
      ))}
      {loose.length > 0 && <PhotoGrid product={product} colourId={null} photos={loose} onChange={onChange} />}

      <form onSubmit={addColour} className="flex flex-wrap items-end gap-3 rounded-lg border border-dashed border-line p-4">
        <div className="min-w-48 flex-1">
          <TextInput label="New colour" value={name} onChange={(e) => setName(e.target.value)} error={errors.name?.[0]} placeholder="e.g. Navy" maxLength={40} />
        </div>
        <div className="flex flex-col gap-1">
          <label htmlFor="new-swatch" className="text-sm font-semibold">
            Swatch
          </label>
          <input id="new-swatch" type="color" value={hex} onChange={(e) => setHex(e.target.value.toUpperCase())} className="h-10 w-16 rounded border border-line" />
          {errors.swatchHex && <p className="text-xs text-sale">{errors.swatchHex[0]}</p>}
        </div>
        <Button type="submit" variant="primary" disabled={!name.trim()}>
          Add colour
        </Button>
      </form>
    </div>
  );
}

function ColourSection({ product, colour, onChange, onRefresh }: { product: AdminProduct; colour: AdminColour; onChange: (p: AdminProduct) => void; onRefresh: () => Promise<void> }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [editing, setEditing] = useState(false);
  const [name, setName] = useState(colour.name);
  const [hex, setHex] = useState(colour.swatchHex);
  const [uploads, setUploads] = useState<UploadProgress[]>([]);
  const photos = product.media.filter((m) => m.colourId === colour.id && m.status !== "deleted").sort((a, b) => a.sortOrder - b.sortOrder);

  const rename = async (event: FormEvent) => {
    event.preventDefault();
    try {
      onChange(await api<AdminProduct>(`/api/v1/admin/products/${product.id}/colours/${colour.id}`, { method: "PUT", body: { name: name.trim(), swatchHex: hex, sortOrder: colour.sortOrder } }));
      setEditing(false);
    } catch (e) {
      toast.error(message(e, "The colour could not be saved."));
    }
  };

  const remove = async () => {
    if (!(await confirm({ title: `Remove ${colour.name}?`, message: "Its photos and sizes go too. Sizes with stock cannot be removed.", confirmLabel: "Remove", danger: true }))) {
      return;
    }

    try {
      onChange(await api<AdminProduct>(`/api/v1/admin/products/${product.id}/colours/${colour.id}`, { method: "DELETE" }));
      toast.info(`${colour.name} removed.`);
    } catch (e) {
      toast.error(message(e, "The colour could not be removed."));
    }
  };

  const upload = async (files: File[]) => {
    const ids = await uploadPhotos(files, { purpose: "product", productId: product.id, colourId: colour.id, kind: "packshot" }, setUploads);
    if (ids.length > 0) {
      await onRefresh();
      setUploads((all) => all.filter((u) => u.error));
    }
  };

  return (
    <section aria-label={`${colour.name} photos`} className="flex flex-col gap-3 rounded-lg border border-line p-4">
      {editing ? (
        <form onSubmit={rename} className="flex flex-wrap items-end gap-3">
          <TextInput label="Colour name" value={name} onChange={(e) => setName(e.target.value)} maxLength={40} />
          <div className="flex flex-col gap-1">
            <label htmlFor={`swatch-${colour.id}`} className="text-sm font-semibold">
              Swatch
            </label>
            <input id={`swatch-${colour.id}`} type="color" value={hex} onChange={(e) => setHex(e.target.value.toUpperCase())} className="h-10 w-16 rounded border border-line" />
          </div>
          <Button type="submit" variant="primary">
            Save
          </Button>
          <Button onClick={() => setEditing(false)}>Cancel</Button>
        </form>
      ) : (
        <div className="flex items-center gap-3">
          <span className="h-6 w-6 rounded-full border border-line" style={{ backgroundColor: colour.swatchHex }} aria-hidden="true" />
          <h2 className="mr-auto text-lg font-bold">{colour.name}</h2>
          <Button onClick={() => setEditing(true)}>Edit</Button>
          <Button variant="danger" onClick={remove}>
            Remove
          </Button>
        </div>
      )}

      <PhotoGrid product={product} colourId={colour.id} photos={photos} onChange={onChange} />

      <Dropzone label={`Add ${colour.name} photos`} accept={ACCEPTED_TYPES} maxBytes={MAX_BYTES} onFiles={upload} onReject={(messages) => toast.error(messages.join(" "))} />
      {uploads.length > 0 && (
        <ul aria-label="Uploads" className="flex flex-col gap-2 text-sm">
          {uploads.map((u, i) => (
            <li key={`${u.file.name}-${i}`} className="flex items-center gap-3">
              <span className="w-48 truncate">{u.file.name}</span>
              {u.error ? (
                <span className="text-sale">{u.error}</span>
              ) : (
                <progress max={100} value={u.percent} aria-label={`${u.file.name} upload`} className="h-2 flex-1" />
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function PhotoGrid({ product, colourId, photos, onChange }: { product: AdminProduct; colourId: string | null; photos: AdminMedia[]; onChange: (p: AdminProduct) => void }) {
  const toast = useToast();
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }));

  const onDragEnd = async ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) {
      return;
    }

    const order = arrayMove(photos, photos.findIndex((p) => p.id === active.id), photos.findIndex((p) => p.id === over.id));
    const sorted = new Map(order.map((p, i) => [p.id, i]));
    const before = product;
    onChange({ ...product, media: product.media.map((m) => (sorted.has(m.id) ? { ...m, sortOrder: sorted.get(m.id)! } : m)) });
    try {
      await api("/api/v1/admin/media/reorder", { method: "POST", body: { productId: product.id, colourId, mediaIds: order.map((p) => p.id) } });
    } catch (e) {
      onChange(before);
      toast.error(message(e, "The new order could not be saved."));
    }
  };

  if (photos.length === 0) {
    return <p className="text-sm text-muted">No photos yet. The first photo is the one shoppers see on the product card.</p>;
  }

  return (
    <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
      <SortableContext items={photos.map((p) => p.id)} strategy={rectSortingStrategy}>
        <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5" aria-label="Photos, in display order">
          {photos.map((photo, i) => (
            <PhotoCard key={photo.id} photo={photo} position={i + 1} product={product} onChange={onChange} />
          ))}
        </ul>
      </SortableContext>
    </DndContext>
  );
}

function PhotoCard({ photo, position, product, onChange }: { photo: AdminMedia; position: number; product: AdminProduct; onChange: (p: AdminProduct) => void }) {
  const toast = useToast();
  const confirm = useConfirm();
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: photo.id });
  const [alt, setAlt] = useState(photo.alt);
  const src = variantUrl(photo.variantKeys, "thumb");

  const replaceMedia = (state: Partial<AdminMedia>) => onChange({ ...product, media: product.media.map((m) => (m.id === photo.id ? { ...m, ...state } : m)) });

  const patch = async (body: { alt?: string; kind?: string }) => {
    try {
      replaceMedia(await api<MediaState>(`/api/v1/admin/media/${photo.id}`, { method: "PATCH", body }));
    } catch (e) {
      toast.error(message(e, "The photo could not be saved."));
    }
  };

  const remove = async () => {
    if (!(await confirm({ title: "Delete this photo?", message: "It is removed from the store and storage.", confirmLabel: "Delete", danger: true }))) {
      return;
    }

    try {
      await api(`/api/v1/admin/media/${photo.id}`, { method: "DELETE" });
      onChange({ ...product, media: product.media.filter((m) => m.id !== photo.id) });
    } catch (e) {
      toast.error(message(e, "The photo could not be deleted."));
    }
  };

  const retry = async () => {
    try {
      replaceMedia(await api<MediaState>(`/api/v1/admin/media/${photo.id}/retry`, { method: "POST" }));
    } catch (e) {
      toast.error(message(e, "The photo could not be retried."));
    }
  };

  return (
    <li
      ref={setNodeRef}
      style={{ transform: CSS.Transform.toString(transform), transition }}
      className={`flex flex-col gap-2 rounded-md border border-line bg-background p-2 ${isDragging ? "z-10 shadow-lg" : ""}`}
    >
      <button type="button" className="relative block aspect-[4/5] w-full cursor-grab overflow-hidden rounded bg-neutral-100" aria-label={`Photo ${position}: drag, or press space and use the arrow keys, to move`} {...attributes} {...listeners}>
        {/* Thumbnails come from the worker at their final size. */}
        {/* eslint-disable-next-line @next/next/no-img-element */}
        {src && <img src={src} alt={photo.alt} className="h-full w-full object-cover" />}
        <span className="absolute left-1 top-1 rounded bg-background/90 px-1.5 text-xs font-semibold">{position}</span>
      </button>
      {photo.status !== "ready" && <StatusBadge status={photo.status} label={photo.status === "uploading" ? "Upload not finished" : undefined} />}
      {photo.status === "failed" && (
        <>
          <p className="text-xs text-sale">{photo.failureReason}</p>
          <Button onClick={retry}>Retry</Button>
        </>
      )}
      <label className="text-xs">
        <span className="font-semibold">Alt text</span>
        <input value={alt} onChange={(e) => setAlt(e.target.value)} onBlur={() => alt !== photo.alt && patch({ alt })} className="mt-1 w-full rounded border border-line px-2 py-1" placeholder="What the photo shows" />
      </label>
      <label className="text-xs">
        <span className="font-semibold">Kind</span>
        <select value={photo.kind} onChange={(e) => patch({ kind: e.target.value })} className="mt-1 w-full rounded border border-line bg-background px-2 py-1">
          {KINDS.map((k) => (
            <option key={k} value={k}>
              {k}
            </option>
          ))}
        </select>
      </label>
      <button type="button" onClick={remove} className="text-left text-xs text-sale underline">
        Delete
      </button>
    </li>
  );
}
