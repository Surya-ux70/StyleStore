"use client";

import Link from "next/link";
import { useState } from "react";
import { api } from "@/lib/api";
import type { AdminProduct, AdminProductPage } from "@/lib/admin/types";
import { ACCEPTED_TYPES, colourKey, MAX_BYTES, parseBulkName, uploadPhotos, type UploadProgress } from "@/lib/admin/upload";
import { Dropzone } from "../ui/Dropzone";
import { Button } from "../ui/Form";
import { useToast } from "../ui/Toasts";

export type PlannedPhoto = { file: File; position: number; product?: { id: string; title: string }; colour?: { id: string; name: string }; problem?: string };

/** Looks up each file's product (by slug) and colour (by name); files that cannot be placed get a problem instead. */
export async function planPhotos(files: File[], loadProduct: (slug: string) => Promise<AdminProduct | null>): Promise<PlannedPhoto[]> {
  const products = new Map<string, AdminProduct | null>();
  const planned: PlannedPhoto[] = [];
  for (const file of files) {
    const parsed = parseBulkName(file.name);
    if (!parsed) {
      planned.push({ file, position: 0, problem: "Name it like oxford-shirt_navy_1.jpg (product slug, colour, number)." });
      continue;
    }

    if (!products.has(parsed.slug)) {
      products.set(parsed.slug, await loadProduct(parsed.slug));
    }

    const product = products.get(parsed.slug);
    const colour = product?.colours.find((c) => colourKey(c.name) === parsed.colour);
    planned.push({
      file,
      position: parsed.position,
      product: product ? { id: product.id, title: product.title } : undefined,
      colour: colour ? { id: colour.id, name: colour.name } : undefined,
      problem: !product ? `No product has the slug "${parsed.slug}".` : !colour ? `${product.title} has no colour "${parsed.colour}" (${product.colours.map((c) => c.name).join(", ") || "no colours yet"}).` : undefined,
    });
  }

  return planned.sort((a, b) => (a.product?.title ?? "").localeCompare(b.product?.title ?? "") || (a.colour?.name ?? "").localeCompare(b.colour?.name ?? "") || a.position - b.position);
}

async function productBySlug(slug: string): Promise<AdminProduct | null> {
  const page = await api<AdminProductPage>(`/api/v1/admin/products?q=${encodeURIComponent(slug)}&limit=10`);
  const row = page.items.find((p) => p.slug === slug);
  return row ? api<AdminProduct>(`/api/v1/admin/products/${row.id}`) : null;
}

/**
 * Bulk photo upload (build plan 7.3): drop many photos named {productSlug}_{colour}_{n}.jpg; each goes to its product and
 * colour in the order of n.
 */
export function BulkPhotoUpload() {
  const toast = useToast();
  const [planned, setPlanned] = useState<PlannedPhoto[] | null>(null);
  const [progress, setProgress] = useState<Map<File, UploadProgress>>(new Map());
  const [busy, setBusy] = useState(false);
  const ready = planned?.filter((p) => !p.problem) ?? [];

  const plan = async (files: File[]) => {
    setBusy(true);
    setProgress(new Map());
    try {
      setPlanned(await planPhotos(files, productBySlug));
    } catch {
      toast.error("The products could not be looked up.");
    } finally {
      setBusy(false);
    }
  };

  const upload = async () => {
    setBusy(true);
    const groups = new Map<string, PlannedPhoto[]>();
    for (const photo of ready) {
      const key = `${photo.product!.id}|${photo.colour!.id}`;
      groups.set(key, [...(groups.get(key) ?? []), photo]);
    }

    let uploaded = 0;
    for (const photos of groups.values()) {
      const ids = await uploadPhotos(
        photos.map((p) => p.file),
        { purpose: "product", productId: photos[0].product!.id, colourId: photos[0].colour!.id, kind: "packshot" },
        (list) => setProgress((all) => new Map([...all, ...list.map((u) => [u.file, u] as const)])),
      );
      uploaded += ids.length;
    }

    setBusy(false);
    toast.info(`${uploaded} photos uploaded; the worker is making the sizes now.`);
  };

  return (
    <div className="flex max-w-5xl flex-col gap-5">
      <Link href="/admin/products" className="text-sm text-muted hover:underline">
        ← Products
      </Link>
      <h1 className="text-2xl font-bold">Bulk photo upload</h1>
      <p className="text-sm text-muted">
        Name each photo <code>productslug_colour_number.jpg</code>, for example <code>oxford-shirt_navy_1.jpg</code>. Photos go to that product and colour, in number order.
      </p>
      <Dropzone label="Choose photos" accept={ACCEPTED_TYPES} maxBytes={MAX_BYTES} onFiles={plan} onReject={(m) => toast.error(m.join(" "))} disabled={busy} />

      {planned && (
        <section aria-label="Photos to upload" className="flex flex-col gap-3">
          <div className="flex items-center gap-3">
            <p className="mr-auto text-sm">
              {ready.length} of {planned.length} photos can be placed.
            </p>
            <Button variant="primary" onClick={upload} disabled={busy || ready.length === 0}>
              Upload {ready.length} photos
            </Button>
          </div>
          <table className="w-full text-sm">
            <caption className="sr-only">Photos and where they go</caption>
            <thead className="text-left text-xs uppercase text-muted">
              <tr>
                <th scope="col" className="py-2">File</th>
                <th scope="col" className="py-2">Product</th>
                <th scope="col" className="py-2">Colour</th>
                <th scope="col" className="py-2">#</th>
                <th scope="col" className="py-2">Status</th>
              </tr>
            </thead>
            <tbody>
              {planned.map((photo) => {
                const state = progress.get(photo.file);
                return (
                  <tr key={photo.file.name} className="border-t border-line">
                    <td className="py-2 font-mono text-xs">{photo.file.name}</td>
                    <td className="py-2">{photo.product?.title ?? "—"}</td>
                    <td className="py-2">{photo.colour?.name ?? "—"}</td>
                    <td className="py-2">{photo.position || "—"}</td>
                    <td className="py-2">
                      {photo.problem ? (
                        <span className="text-sale">{photo.problem}</span>
                      ) : state?.error ? (
                        <span className="text-sale">{state.error}</span>
                      ) : state ? (
                        state.done ? "Uploaded" : <progress max={100} value={state.percent} aria-label={`${photo.file.name} upload`} />
                      ) : (
                        "Ready"
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </section>
      )}
    </div>
  );
}
