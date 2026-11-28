/**
 * The category tree as a flat list with depths, which is what drag and drop works on: dragging a row moves its whole
 * subtree, indenting makes it a child of the row above. The API takes the result as {nodes: [{id, parentId}]} in order.
 */

import type { AdminCategory } from "./types";

/** At most three levels (depth 0, 1, 2), as the API allows. */
export const MAX_DEPTH = 2;

export type FlatNode = { id: string; name: string; slug: string; productCount: number; depth: number };

export function flatten(nodes: AdminCategory[], depth = 0): FlatNode[] {
  return nodes.flatMap((n) => [{ id: n.id, name: n.name, slug: n.slug, productCount: n.productCount, depth }, ...flatten(n.children, depth + 1)]);
}

/** The row and every row below it that is deeper (its subtree). */
export function subtreeEnd(list: FlatNode[], index: number): number {
  let end = index + 1;
  while (end < list.length && list[end].depth > list[index].depth) {
    end++;
  }

  return end;
}

/** Keeps the tree valid: the first row at the top, nobody deeper than one below the row above, nobody below MAX_DEPTH. */
export function normalise(list: FlatNode[]): FlatNode[] {
  const result: FlatNode[] = [];
  for (const node of list) {
    const above = result.at(-1);
    const depth = Math.max(0, Math.min(node.depth, above ? above.depth + 1 : 0, MAX_DEPTH));
    result.push({ ...node, depth });
  }

  return result;
}

/**
 * Moves the row (with its subtree) to where <paramref name="overId"/> is: before it when moving up, after it (and its
 * subtree) when moving down. The moved row takes the level of the row it was dropped on; indent it afterwards to nest it.
 */
export function moveNode(list: FlatNode[], activeId: string, overId: string): FlatNode[] {
  const from = list.findIndex((n) => n.id === activeId);
  const to = list.findIndex((n) => n.id === overId);
  if (from < 0 || to < 0 || from === to) {
    return list;
  }

  const end = subtreeEnd(list, from);
  if (to > from && to < end) {
    return list; // dropped onto its own child
  }

  const block = list.slice(from, end);
  const shift = list[to].depth - block[0].depth;
  const rest = [...list.slice(0, from), ...list.slice(end)];
  const target = rest.findIndex((n) => n.id === overId);
  const insertAt = to > from ? subtreeEnd(rest, target) : target;
  const moved = block.map((n) => ({ ...n, depth: n.depth + shift }));
  return normalise([...rest.slice(0, insertAt), ...moved, ...rest.slice(insertAt)]);
}

/** Indent (+1) or outdent (-1) a row with its subtree; returns the list unchanged when that is not allowed. */
export function shiftNode(list: FlatNode[], id: string, by: 1 | -1): FlatNode[] {
  const index = list.findIndex((n) => n.id === id);
  if (index < 0) {
    return list;
  }

  const end = subtreeEnd(list, index);
  const node = list[index];
  const newDepth = node.depth + by;
  const deepest = Math.max(...list.slice(index, end).map((n) => n.depth)) + by;
  if (newDepth < 0 || deepest > MAX_DEPTH || (by === 1 && (index === 0 || newDepth > list[index - 1].depth + 1))) {
    return list;
  }

  return normalise(list.map((n, i) => (i >= index && i < end ? { ...n, depth: n.depth + by } : n)));
}

/** The tree for PUT /admin/categories/tree: every node once, in order, with its parent. */
export function toTreeInput(list: FlatNode[]): { nodes: { id: string; parentId: string | null }[] } {
  const parents: string[] = [];
  return {
    nodes: list.map((n) => {
      parents[n.depth] = n.id;
      return { id: n.id, parentId: n.depth === 0 ? null : parents[n.depth - 1] };
    }),
  };
}
