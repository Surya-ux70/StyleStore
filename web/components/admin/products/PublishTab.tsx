"use client";

import { useEffect, useState } from "react";
import ReactMarkdown from "react-markdown";
import { api, ApiError } from "@/lib/api";
import { rupees, type AdminProduct } from "@/lib/admin/types";
import { variantUrl, type VariantKeys } from "@/lib/media";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button } from "../ui/Form";
import { ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

/** GET /admin/products/{id}/preview: the product page data exactly as the store would get it. */
export type ProductPreview = {
  title: string;
  description: string;
  priceMinor: number;
  compareAtMinor: number | null;
  attributes: Record<string, string>;
  modelInfo: string | null;
  colours: { id: string; name: string; swatchHex: string }[];
  sizes: string[];
  media: { id: string; colourId: string | null; alt: string; variants: VariantKeys }[];
  sizeChart: { name: string } | null;
  categories: { slug: string; name: string }[];
};

/** Preview & publish: the store's view of the product, what still blocks publishing, and the status buttons. */
export function PublishTab({ product, onChange }: { product: AdminProduct; onChange: (p: AdminProduct) => void }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [preview, setPreview] = useState<ProductPreview | null>(null);
  const [failed, setFailed] = useState(false);
  const [problems, setProblems] = useState<string[]>([]);
  const [colourId, setColourId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let active = true;
    api<ProductPreview>(`/api/v1/admin/products/${product.id}/preview`)
      .then((p) => active && setPreview(p))
      .catch(() => active && setFailed(true));
    return () => {
      active = false;
    };
  }, [product]);

  const change = async (action: "publish" | "unpublish" | "archive") => {
    if (action !== "publish" && !(await confirm({ title: action === "archive" ? "Archive this product?" : "Unpublish this product?", message: "It leaves the store straight away.", confirmLabel: action === "archive" ? "Archive" : "Unpublish", danger: action === "archive" }))) {
      return;
    }

    setBusy(true);
    setProblems([]);
    try {
      onChange(await api<AdminProduct>(`/api/v1/admin/products/${product.id}/${action}`, { method: "POST" }));
      toast.info(action === "publish" ? "Published: it will be in the store within a minute." : action === "archive" ? "Archived." : "Unpublished.");
    } catch (e) {
      if (e instanceof ApiError && e.problem.errors?.publish) {
        setProblems(e.problem.errors.publish);
      } else {
        toast.error(e instanceof ApiError ? (e.problem.errors ? Object.values(e.problem.errors)[0][0] : e.message) : "The status could not be changed.");
      }
    } finally {
      setBusy(false);
    }
  };

  const shown = preview?.colours.find((c) => c.id === colourId) ?? preview?.colours[0];
  const photos = preview?.media.filter((m) => m.colourId === shown?.id) ?? [];

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_20rem]">
      <section aria-label="Store preview" className="rounded-lg border border-line p-5">
        {failed && <ErrorState message="The preview could not be loaded." />}
        {!preview && !failed && <Loading />}
        {preview && (
          <div className="grid gap-5 md:grid-cols-2">
            <div className="grid grid-cols-2 gap-2">
              {photos.length === 0 && <div className="col-span-2 flex aspect-[4/5] items-center justify-center rounded bg-neutral-100 text-sm text-muted">No ready photos for this colour</div>}
              {photos.slice(0, 4).map((m) => {
                const src = variantUrl(m.variants, "card");
                // eslint-disable-next-line @next/next/no-img-element
                return src ? <img key={m.id} src={src} alt={m.alt} className="aspect-[4/5] w-full rounded object-cover" /> : null;
              })}
            </div>
            <div className="flex flex-col gap-3">
              <p className="text-xs uppercase text-muted">{preview.categories.map((c) => c.name).join(" / ")}</p>
              <h2 className="text-xl font-bold">{preview.title}</h2>
              <p className="text-lg">
                {preview.priceMinor > 0 ? rupees(preview.priceMinor) : "No price yet"}
                {preview.compareAtMinor && <span className="ml-2 text-sm text-muted line-through">{rupees(preview.compareAtMinor)}</span>}
              </p>
              {preview.colours.length > 0 && (
                <div role="radiogroup" aria-label="Colour" className="flex gap-2">
                  {preview.colours.map((c) => (
                    <button
                      key={c.id}
                      type="button"
                      role="radio"
                      aria-checked={c.id === shown?.id}
                      aria-label={c.name}
                      onClick={() => setColourId(c.id)}
                      className={`h-7 w-7 rounded-full border-2 ${c.id === shown?.id ? "border-foreground" : "border-line"}`}
                      style={{ backgroundColor: c.swatchHex }}
                    />
                  ))}
                </div>
              )}
              <p className="text-sm">Sizes: {preview.sizes.join(", ") || "none yet"}</p>
              {preview.modelInfo && <p className="text-sm text-muted">{preview.modelInfo}</p>}
              <dl className="grid grid-cols-2 gap-x-3 text-sm">
                {Object.entries(preview.attributes).map(([key, value]) => (
                  <div key={key} className="contents">
                    <dt className="capitalize text-muted">{key}</dt>
                    <dd>{value}</dd>
                  </div>
                ))}
              </dl>
              <div className="text-sm [&_li]:ml-5 [&_li]:list-disc [&_p]:mb-2">
                <ReactMarkdown>{preview.description}</ReactMarkdown>
              </div>
              {preview.sizeChart && <p className="text-sm underline">Size chart: {preview.sizeChart.name}</p>}
            </div>
          </div>
        )}
      </section>

      <aside className="flex flex-col gap-3">
        <h2 className="text-base font-bold">Status</h2>
        {product.status === "active" ? (
          <>
            <p className="text-sm">Live in the store.</p>
            <Button onClick={() => change("unpublish")} disabled={busy}>
              Unpublish
            </Button>
          </>
        ) : (
          <>
            <p className="text-sm">{product.status === "archived" ? "Archived: not in the store." : "Draft: only admins can see it."}</p>
            <Button variant="primary" onClick={() => change("publish")} disabled={busy}>
              Publish
            </Button>
          </>
        )}
        {product.status !== "archived" && (
          <Button variant="danger" onClick={() => change("archive")} disabled={busy}>
            Archive
          </Button>
        )}
        {problems.length > 0 && (
          <div role="alert" className="rounded-md border border-sale p-3 text-sm text-sale">
            <p className="font-semibold">Before publishing:</p>
            <ul className="ml-5 list-disc">
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          </div>
        )}
      </aside>
    </div>
  );
}
