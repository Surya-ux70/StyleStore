"use client";

import Link from "next/link";
import { Sheet } from "../ui/Sheet";
import { BagContents } from "./BagContents";
import { useBag } from "./BagProvider";

/** The bag drawer on every page (LLD: "Bag (also a drawer on every page)"). Opens after adding and from the bag icon. */
export function BagDrawer() {
  const { drawerOpen, setDrawerOpen, count } = useBag();
  const close = () => setDrawerOpen(false);
  return (
    <Sheet open={drawerOpen} onClose={close} title={count > 0 ? `Your bag (${count})` : "Your bag"} side="right">
      <div className="flex flex-col gap-3">
        <BagContents compact onNavigate={close} />
        {count > 0 && (
          <Link href="/bag" onClick={close} className="text-center text-sm underline">
            View bag
          </Link>
        )}
      </div>
    </Sheet>
  );
}
