import { describe, expect, it } from "vitest";
import { moveNode, normalise, shiftNode, toTreeInput, type FlatNode } from "./tree";

const node = (id: string, depth: number): FlatNode => ({ id, name: id, slug: id, productCount: 0, depth });
const shape = (list: FlatNode[]) => list.map((n) => `${"-".repeat(n.depth)}${n.id}`);

// Topwear > Shirts > Formal, Topwear > Tees, Bottoms
const tree = [node("top", 0), node("shirts", 1), node("formal", 2), node("tees", 1), node("bottoms", 0)];

describe("category tree", () => {
  it("turns depths into parents for the API", () => {
    expect(toTreeInput(tree).nodes).toEqual([
      { id: "top", parentId: null },
      { id: "shirts", parentId: "top" },
      { id: "formal", parentId: "shirts" },
      { id: "tees", parentId: "top" },
      { id: "bottoms", parentId: null },
    ]);
  });

  it("moves a row with its subtree", () => {
    expect(shape(moveNode(tree, "shirts", "bottoms"))).toEqual(["top", "-tees", "bottoms", "shirts", "-formal"]); // takes the level it was dropped on
    expect(shape(moveNode(tree, "bottoms", "shirts"))).toEqual(["top", "-bottoms", "-shirts", "--formal", "-tees"]);
    expect(shape(moveNode(tree, "bottoms", "top"))).toEqual(["bottoms", "top", "-shirts", "--formal", "-tees"]);
  });

  it("will not drop a row onto its own child", () => {
    expect(moveNode(tree, "top", "formal")).toBe(tree);
  });

  it("indents under the row above and outdents with the subtree, within three levels", () => {
    expect(shape(shiftNode(tree, "bottoms", 1))).toEqual(["top", "-shirts", "--formal", "-tees", "-bottoms"]);
    expect(shape(shiftNode(tree, "shirts", -1))).toEqual(["top", "shirts", "-formal", "-tees", "bottoms"]);
    expect(shiftNode(tree, "top", 1)).toBe(tree); // the first row stays at the top
    expect(shiftNode(tree, "tees", 1)).not.toBe(tree);
    expect(shiftNode(shiftNode(tree, "tees", 1), "tees", 1)).toEqual(shiftNode(tree, "tees", 1)); // depth 3 is too deep
  });

  it("repairs impossible depths", () => {
    expect(shape(normalise([node("a", 2), node("b", 5), node("c", 0)]))).toEqual(["a", "-b", "c"]);
  });
});
