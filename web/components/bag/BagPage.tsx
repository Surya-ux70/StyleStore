"use client";

import { BagContents } from "./BagContents";
import { useBag } from "./BagProvider";

/** /bag (LLD: browser-rendered, never cached): the bag with room for the summary beside it. */
export function BagPage() {
  const { count } = useBag();
  return (
    <div className="mx-auto max-w-store px-4 py-6 md:px-6">
      <h1 className="mb-6 font-display text-[1.75rem] font-bold uppercase">
        Your bag{count > 0 && <span className="ml-2 text-base font-normal text-grey-500 normal-case">{count === 1 ? "1 item" : `${count} items`}</span>}
      </h1>
      <BagContents />
    </div>
  );
}
