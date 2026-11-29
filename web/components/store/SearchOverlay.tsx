"use client";

import dynamic from "next/dynamic";
import type { MenuItem } from "@/lib/store/types";
import { useShell } from "./ShellProvider";

// The panel (suggestions, recent searches) is downloaded when search is first opened, not with every page.
const SearchPanel = dynamic(() => import("./SearchPanel").then((m) => m.SearchPanel), { ssr: false });

/** The search overlay, opened from the top bar. */
export function SearchOverlay({ menu }: { menu: MenuItem[] }) {
  const { searchOpen, setSearchOpen } = useShell();
  return searchOpen ? <SearchPanel menu={menu} onClose={() => setSearchOpen(false)} /> : null;
}
