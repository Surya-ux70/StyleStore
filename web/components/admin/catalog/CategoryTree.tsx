"use client";

import { closestCenter, DndContext, KeyboardSensor, PointerSensor, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { SortableContext, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import { flatten, MAX_DEPTH, moveNode, shiftNode, toTreeInput, type FlatNode } from "@/lib/admin/tree";
import type { AdminCategory } from "@/lib/admin/types";
import { useConfirm } from "../ui/ConfirmDialog";
import { Button, Select, TextInput } from "../ui/Form";
import { EmptyState, ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";

/**
 * Categories (build plan 7.5): a drag-and-drop tree up to three levels deep. Drag a row (its sub-categories come along) or
 * use the arrow buttons; indent to nest under the row above. Changes are kept until "Save order".
 */
export function CategoryTree() {
  const toast = useToast();
  const confirm = useConfirm();
  const [saved, setSaved] = useState<FlatNode[] | null>(null);
  const [list, setList] = useState<FlatNode[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [name, setName] = useState("");
  const [parentId, setParentId] = useState("");
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [editing, setEditing] = useState<string | null>(null);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }));

  const show = (tree: AdminCategory[]) => {
    const flat = flatten(tree);
    setSaved(flat);
    setList(flat);
  };

  useEffect(() => {
    api<AdminCategory[]>("/api/v1/admin/categories").then(show, (e: unknown) => setError(firstProblem(e, "Categories could not be loaded.")));
  }, []);

  if (error) return <ErrorState message={error} />;
  if (!list || !saved) return <Loading />;

  const dirty = JSON.stringify(list.map((n) => [n.id, n.depth])) !== JSON.stringify(saved.map((n) => [n.id, n.depth]));

  const onDragEnd = ({ active, over }: DragEndEvent) => over && setList(moveNode(list, String(active.id), String(over.id)));

  const move = (id: string, by: -1 | 1) => {
    const index = list.findIndex((n) => n.id === id);
    // Up: in front of the previous row of the same or a higher level; down: behind the next one.
    let target = index + by;
    while (target >= 0 && target < list.length && list[target].depth > list[index].depth) target += by;
    if (target >= 0 && target < list.length) setList(moveNode(list, id, list[target].id));
  };

  const saveOrder = async () => {
    try {
      show(await api<AdminCategory[]>("/api/v1/admin/categories/tree", { method: "PUT", body: toTreeInput(list) }));
      toast.info("Category order saved.");
    } catch (e) {
      toast.error(firstProblem(e, "The order could not be saved."));
    }
  };

  const add = async (event: FormEvent) => {
    event.preventDefault();
    setErrors({});
    try {
      await api("/api/v1/admin/categories", { method: "POST", body: { name: name.trim(), parentId: parentId || null } });
      show(await api<AdminCategory[]>("/api/v1/admin/categories"));
      setName("");
      toast.info("Category added.");
    } catch (e) {
      setErrors(fieldErrors(e));
      if (!Object.keys(fieldErrors(e)).length) toast.error(firstProblem(e, "The category could not be added."));
    }
  };

  const remove = async (node: FlatNode) => {
    if (!(await confirm({ title: `Delete ${node.name}?`, confirmLabel: "Delete", danger: true }))) return;
    try {
      await api(`/api/v1/admin/categories/${node.id}`, { method: "DELETE" });
      show(await api<AdminCategory[]>("/api/v1/admin/categories"));
      toast.info(`${node.name} deleted.`);
    } catch (e) {
      toast.error(firstProblem(e, "The category could not be deleted."));
    }
  };

  return (
    <div className="flex max-w-3xl flex-col gap-5">
      {list.length === 0 ? (
        <EmptyState title="No categories yet">Add the first one below, for example Shirts.</EmptyState>
      ) : (
        <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
          <SortableContext items={list.map((n) => n.id)} strategy={verticalListSortingStrategy}>
            <ul aria-label="Category tree" className="flex flex-col gap-1">
              {list.map((node, i) => (
                <TreeRow
                  key={node.id}
                  node={node}
                  editing={editing === node.id}
                  canIndent={i > 0 && node.depth < MAX_DEPTH && node.depth <= list[i - 1].depth}
                  onEdit={() => setEditing(node.id)}
                  onDone={async (changed) => {
                    setEditing(null);
                    if (changed) show(await api<AdminCategory[]>("/api/v1/admin/categories"));
                  }}
                  onShift={(by) => setList(shiftNode(list, node.id, by))}
                  onMove={(by) => move(node.id, by)}
                  onDelete={() => remove(node)}
                />
              ))}
            </ul>
          </SortableContext>
        </DndContext>
      )}
      {dirty && (
        <div role="status" className="flex items-center gap-3 rounded-md border border-line bg-neutral-50 px-3 py-2 text-sm">
          <span className="mr-auto">The order has changed.</span>
          <Button onClick={() => setList(saved)}>Undo</Button>
          <Button variant="primary" onClick={saveOrder}>
            Save order
          </Button>
        </div>
      )}

      <form onSubmit={add} className="flex flex-wrap items-end gap-3 rounded-lg border border-dashed border-line p-4">
        <div className="min-w-48 flex-1">
          <TextInput label="New category" value={name} onChange={(e) => setName(e.target.value)} error={errors.name?.[0] ?? errors.slug?.[0]} maxLength={80} />
        </div>
        <div className="min-w-48">
          <Select label="Inside" value={parentId} onChange={(e) => setParentId(e.target.value)} error={errors.parentId?.[0]} placeholder="Top level" options={saved.filter((n) => n.depth < MAX_DEPTH).map((n) => ({ value: n.id, label: `${"— ".repeat(n.depth)}${n.name}` }))} />
        </div>
        <Button type="submit" variant="primary" disabled={!name.trim()}>
          Add
        </Button>
      </form>
    </div>
  );
}

function TreeRow({
  node,
  editing,
  canIndent,
  onEdit,
  onDone,
  onShift,
  onMove,
  onDelete,
}: {
  node: FlatNode;
  editing: boolean;
  canIndent: boolean;
  onEdit: () => void;
  onDone: (changed: boolean) => void;
  onShift: (by: 1 | -1) => void;
  onMove: (by: 1 | -1) => void;
  onDelete: () => void;
}) {
  const toast = useToast();
  const { attributes, listeners, setNodeRef, transform, transition } = useSortable({ id: node.id });
  const [name, setName] = useState(node.name);
  const [slug, setSlug] = useState(node.slug);

  const rename = async (event: FormEvent) => {
    event.preventDefault();
    try {
      // The image stays as it is: PUT replaces name, slug and image, so send the current image back.
      const current = await api<AdminCategory>(`/api/v1/admin/categories/${node.id}`);
      await api(`/api/v1/admin/categories/${node.id}`, { method: "PUT", body: { name: name.trim(), slug: slug.trim(), imageKey: current.imageKey } });
      onDone(true);
    } catch (e) {
      toast.error(firstProblem(e, "The category could not be saved."));
    }
  };

  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition, marginLeft: node.depth * 28 }} className="flex items-center gap-2 rounded-md border border-line bg-background px-2 py-1.5">
      <button type="button" className="cursor-grab px-1 text-muted" aria-label={`Move ${node.name}: drag, or press space and use the arrow keys`} {...attributes} {...listeners}>
        ⠿
      </button>
      {editing ? (
        <form onSubmit={rename} className="flex flex-1 flex-wrap items-center gap-2">
          <input aria-label="Name" value={name} onChange={(e) => setName(e.target.value)} className="rounded border border-line px-2 py-1 text-sm" />
          <input aria-label="Slug" value={slug} onChange={(e) => setSlug(e.target.value)} className="rounded border border-line px-2 py-1 font-mono text-xs" />
          <Button type="submit" variant="primary">
            Save
          </Button>
          <Button onClick={() => onDone(false)}>Cancel</Button>
        </form>
      ) : (
        <>
          <span className="flex-1 text-sm">
            <span className="font-semibold">{node.name}</span> <span className="font-mono text-xs text-muted">/{node.slug}</span>
            <span className="ml-2 text-xs text-muted">{node.productCount} products</span>
          </span>
          <button type="button" className="px-1 text-sm" aria-label={`Move ${node.name} up`} onClick={() => onMove(-1)}>
            ↑
          </button>
          <button type="button" className="px-1 text-sm" aria-label={`Move ${node.name} down`} onClick={() => onMove(1)}>
            ↓
          </button>
          <button type="button" className="px-1 text-sm disabled:opacity-30" aria-label={`Move ${node.name} out a level`} disabled={node.depth === 0} onClick={() => onShift(-1)}>
            ←
          </button>
          <button type="button" className="px-1 text-sm disabled:opacity-30" aria-label={`Put ${node.name} inside the category above`} disabled={!canIndent} onClick={() => onShift(1)}>
            →
          </button>
          <button type="button" className="text-sm underline" onClick={onEdit}>
            Rename
          </button>
          <button type="button" className="text-sm text-sale underline" onClick={onDelete}>
            Delete
          </button>
        </>
      )}
    </li>
  );
}
