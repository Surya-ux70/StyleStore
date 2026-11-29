"use client";

import { closestCenter, DndContext, KeyboardSensor, PointerSensor, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { arrayMove, SortableContext, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import { BLOCK_LABELS, blockErrors, firstLine, fromLocalInput, newBlock, newBlockId, scheduleState, summary, toLocalInput, type Block, type BlockType } from "@/lib/admin/blocks";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { mediaUrl } from "@/lib/media";
import { Badge, StatusBadge } from "../ui/Badge";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, Select, TextInput } from "../ui/Form";
import { ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";
import { BlockFields, type Choices } from "./BlockFields";

export type AdminPage = { key: string; title: string; draftBlocks: Block[]; publishedBlocks: Block[]; publishedAt: string | null; updatedAt: string; hasUnpublishedChanges: boolean };

type PreviewBlock = { id: string; type: BlockType; data: Record<string, unknown> };

/** Edits one page's draft: blocks in order (drag to reorder), each with an optional schedule; preview at any time; publish. */
export function PageEditor({ pageKey, choices, onChanged }: { pageKey: string; choices: Choices; onChanged: () => void }) {
  const toast = useToast();
  const confirm = useConfirm();
  const [page, setPage] = useState<AdminPage | null>(null);
  const [title, setTitle] = useState("");
  const [blocks, setBlocks] = useState<Block[]>([]);
  const [open, setOpen] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [loadError, setLoadError] = useState<string | null>(null);
  const [adding, setAdding] = useState<BlockType | "">("");
  const [previewAt, setPreviewAt] = useState("");
  const [preview, setPreview] = useState<PreviewBlock[] | null>(null);
  const [busy, setBusy] = useState(false);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }));

  useEffect(() => {
    let active = true;
    api<AdminPage>(`/api/v1/admin/pages/${pageKey}`)
      .then((p) => {
        if (!active) return;
        setPage(p);
        setTitle(p.title);
        setBlocks(p.draftBlocks);
      })
      .catch((e: unknown) => active && setLoadError(firstProblem(e, "The page could not be loaded.")));
    return () => {
      active = false;
    };
  }, [pageKey]);

  if (loadError) return <ErrorState message={loadError} />;
  if (!page) return <Loading />;

  const dirty = title !== page.title || JSON.stringify(blocks) !== JSON.stringify(page.draftBlocks);
  const now = new Date();

  const update = (id: string, change: Partial<Block>) => setBlocks((all) => all.map((b) => (b.id === id ? ({ ...b, ...change } as Block) : b)));

  const saveDraft = async (): Promise<boolean> => {
    setBusy(true);
    setErrors({});
    try {
      const saved = await api<AdminPage>(`/api/v1/admin/pages/${pageKey}`, { method: "PUT", body: { title, blocks } });
      setPage(saved);
      setBlocks(saved.draftBlocks);
      setTitle(saved.title);
      onChanged();
      return true;
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The draft could not be saved."));
      return false;
    } finally {
      setBusy(false);
    }
  };

  const publish = async () => {
    if (!(await confirm({ title: `Publish ${page.title}?`, message: "Shoppers see it within a minute.", confirmLabel: "Publish" }))) return;
    if (dirty && !(await saveDraft())) return;
    setBusy(true);
    try {
      const saved = await api<AdminPage>(`/api/v1/admin/pages/${pageKey}/publish`, { method: "POST" });
      setPage(saved);
      setBlocks(saved.draftBlocks);
      onChanged();
      toast.info("Published.");
    } catch (e) {
      setErrors(fieldErrors(e));
      toast.error(firstProblem(e, "The page could not be published."));
    } finally {
      setBusy(false);
    }
  };

  const showPreview = async () => {
    if (dirty && !(await saveDraft())) return;
    const at = fromLocalInput(previewAt);
    try {
      const result = await api<{ blocks: PreviewBlock[] }>(`/api/v1/admin/pages/${pageKey}/preview${at ? `?at=${encodeURIComponent(at)}` : ""}`);
      setPreview(result.blocks);
    } catch (e) {
      toast.error(firstProblem(e, "The preview could not be loaded."));
    }
  };

  const onDragEnd = ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) return;
    const ids = blocks.map((b) => b.id);
    setBlocks(arrayMove(blocks, ids.indexOf(String(active.id)), ids.indexOf(String(over.id))));
  };

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center gap-3">
        <h2 className="text-lg font-bold">{page.title}</h2>
        {page.publishedAt ? <StatusBadge status="published" label={`Published ${new Date(page.publishedAt).toLocaleString()}`} /> : <StatusBadge status="draft" label="Never published" />}
        {(page.hasUnpublishedChanges || dirty) && page.publishedAt && <StatusBadge status="unpublished" label="Unpublished changes" />}
      </div>
      <div className="max-w-md">
        <TextInput label="Page title" value={title} onChange={(e) => setTitle(e.target.value)} error={errors.title?.[0]} />
      </div>
      {errors.blocks && <p role="alert" className="text-sm text-sale">{errors.blocks[0]}</p>}

      <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
        <SortableContext items={blocks.map((b) => b.id)} strategy={verticalListSortingStrategy}>
          <ol aria-label="Blocks, top to bottom" className="flex flex-col gap-2">
            {blocks.map((block, i) => {
              const problems = Object.fromEntries(blockErrors(errors, i));
              return (
                <BlockCard
                  key={block.id}
                  block={block}
                  index={i}
                  open={open === block.id || Object.keys(problems).length > 0}
                  problems={problems}
                  state={scheduleState(block, now)}
                  onToggle={() => setOpen(open === block.id ? null : block.id)}
                  onRemove={async () => (await confirm({ title: `Remove this ${BLOCK_LABELS[block.type].toLowerCase()}?`, confirmLabel: "Remove", danger: true })) && setBlocks(blocks.filter((b) => b.id !== block.id))}
                >
                  <div className="grid gap-3 sm:grid-cols-2">
                    <TextInput label="Show from (optional)" type="datetime-local" value={toLocalInput(block.startsAt)} onChange={(e) => update(block.id, { startsAt: fromLocalInput(e.target.value) })} error={problems.startsAt} />
                    <TextInput label="Hide from (optional)" type="datetime-local" value={toLocalInput(block.endsAt)} onChange={(e) => update(block.id, { endsAt: fromLocalInput(e.target.value) })} error={problems.endsAt} />
                  </div>
                  <BlockFields block={block} choices={choices} errors={problems} onChange={(data) => update(block.id, { data } as Partial<Block>)} />
                </BlockCard>
              );
            })}
          </ol>
        </SortableContext>
      </DndContext>
      {blocks.length === 0 && <p className="text-sm text-muted">No blocks yet. Add a hero banner to start.</p>}

      <div className="flex flex-wrap items-end gap-3">
        <div className="w-56">
          <Select label="Add a block" value={adding} onChange={(e) => setAdding(e.target.value as BlockType)} placeholder="Choose a type…" options={Object.entries(BLOCK_LABELS).map(([value, label]) => ({ value, label }))} />
        </div>
        <Button
          disabled={!adding || blocks.length >= 30}
          onClick={() => {
            if (!adding) return;
            const block = newBlock(adding, newBlockId());
            setBlocks([...blocks, block]);
            setOpen(block.id);
            setAdding("");
          }}
        >
          Add
        </Button>
      </div>

      <div className="sticky bottom-0 flex flex-wrap items-end gap-3 border-t border-line bg-background py-3">
        <div className="w-60">
          <TextInput label="Preview as of (optional)" type="datetime-local" value={previewAt} onChange={(e) => setPreviewAt(e.target.value)} />
        </div>
        <Button onClick={showPreview} disabled={busy}>
          Preview
        </Button>
        <span className="flex-1" />
        <Button onClick={saveDraft} disabled={busy || !dirty}>
          Save draft
        </Button>
        <Button variant="primary" onClick={publish} disabled={busy}>
          Publish
        </Button>
      </div>

      {preview && (
        <section aria-label="Preview" className="flex flex-col gap-2 rounded-lg border border-line p-4">
          <div className="flex items-center justify-between">
            <h3 className="font-bold">Preview{previewAt ? ` as of ${new Date(previewAt).toLocaleString()}` : ""}</h3>
            <button type="button" className="text-sm underline" onClick={() => setPreview(null)}>
              Close
            </button>
          </div>
          {preview.length === 0 && <p className="text-sm text-muted">Nothing shows at that time.</p>}
          {preview.map((b) => (
            <PreviewRow key={b.id} block={b} />
          ))}
        </section>
      )}
    </div>
  );
}

function BlockCard({ block, index, open, problems, state, onToggle, onRemove, children }: { block: Block; index: number; open: boolean; problems: Record<string, string>; state: ReturnType<typeof scheduleState>; onToggle: () => void; onRemove: () => void; children: React.ReactNode }) {
  const { attributes, listeners, setNodeRef, transform, transition } = useSortable({ id: block.id });
  const hasProblems = Object.keys(problems).length > 0;
  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition }} className={`rounded-lg border bg-background ${hasProblems ? "border-sale" : "border-line"}`}>
      <div className="flex items-center gap-2 px-3 py-2">
        <button type="button" className="cursor-grab px-1 text-muted" aria-label={`Move block ${index + 1}: drag, or press space and use the arrow keys`} {...attributes} {...listeners}>
          ⠿
        </button>
        <button type="button" className="flex flex-1 items-center gap-2 text-left text-sm" aria-expanded={open} onClick={onToggle}>
          <span className="font-semibold">{BLOCK_LABELS[block.type]}</span>
          <span className="truncate text-muted">{summary(block)}</span>
        </button>
        {state === "scheduled" && <Badge tone="warn">Scheduled</Badge>}
        {state === "ended" && <Badge>Ended</Badge>}
        {state === "showing" && <Badge tone="good">Showing now</Badge>}
        {hasProblems && <Badge tone="bad">Needs attention</Badge>}
        <button type="button" className="text-sm text-sale underline" onClick={onRemove}>
          Remove
        </button>
      </div>
      {open && <div className="flex flex-col gap-4 border-t border-line p-3">{children}</div>}
      {problems.block && <p className="px-3 pb-2 text-xs text-sale">{problems.block}</p>}
    </li>
  );
}

function PreviewRow({ block }: { block: PreviewBlock }) {
  const data = block.data as Record<string, unknown>;
  let body: React.ReactNode = null;
  if (block.type === "hero") {
    const slides = data.slides as { desktopImageKey: string; headline?: string | null }[];
    body = (
      <div className="flex gap-2 overflow-x-auto">
        {slides.map((s, i) => (
          <figure key={i} className="w-48 shrink-0">
            {/* eslint-disable-next-line @next/next/no-img-element */}
            <img src={mediaUrl(s.desktopImageKey)} alt="" className="aspect-video w-full rounded object-cover" />
            {s.headline && <figcaption className="text-xs">{s.headline}</figcaption>}
          </figure>
        ))}
      </div>
    );
  } else if (block.type === "category_tiles") {
    body = <p>{(data.tiles as { name: string }[]).map((t) => t.name).join(" · ")}</p>;
  } else if (block.type === "product_rail") {
    body = <p>Products from “{(data.collection as { title: string }).title}”, up to {String(data.limit)}</p>;
  } else if (block.type === "offer_strip") {
    body = <p className="rounded bg-foreground px-3 py-1 text-white">{String(data.text)}</p>;
  } else if (block.type === "image_grid") {
    body = <p>{(data.items as unknown[]).length} images</p>;
  } else if (block.type === "text") {
    body = <p>{String(data.title ?? "") || firstLine(String(data.markdown ?? ""))}</p>;
  } else {
    body = <p>{String(data.title)}</p>;
  }

  return (
    <div className="flex flex-col gap-1 border-t border-line pt-2 text-sm">
      <span className="text-xs uppercase text-muted">{BLOCK_LABELS[block.type]}</span>
      {body}
    </div>
  );
}
