"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { BAG_SOON } from "@/lib/store/site";
import { useToast } from "../ui/Toast";
import { BagIcon, HomeIcon, MenuIcon, SparkIcon } from "./icons";
import { useShell } from "./ShellProvider";

const tab = "flex flex-1 flex-col items-center justify-center gap-0.5 text-[11px] font-semibold tracking-wide uppercase";

/** The phone's bottom tab bar (LLD page anatomy): Home, Menu, New, Bag. Hidden from 1024 px, where the top bar has room. */
export function BottomTabs() {
  return <Tabs pathname={usePathname()} />;
}

/** The same bar without knowing the current page (the static fallback while the path is not known yet). */
export function Tabs({ pathname }: { pathname: string | null }) {
  const { setMenuOpen } = useShell();
  const toast = useToast();
  const current = (href: string) => (pathname === href ? "page" : undefined);

  return (
    <nav aria-label="Shortcuts" className="fixed inset-x-0 bottom-0 z-40 border-t border-grey-200 bg-paper pb-[env(safe-area-inset-bottom)] lg:hidden">
      <div className="flex h-14">
        <Link href="/" className={`${tab} ${pathname === "/" ? "text-ink" : "text-grey-500"}`} aria-current={current("/")}>
          <HomeIcon className="h-5 w-5" /> Home
        </Link>
        <button type="button" className={`${tab} text-grey-500`} onClick={() => setMenuOpen(true)} aria-haspopup="dialog">
          <MenuIcon className="h-5 w-5" /> Menu
        </button>
        <Link href="/new" className={`${tab} ${pathname === "/new" ? "text-ink" : "text-grey-500"}`} aria-current={current("/new")}>
          <SparkIcon className="h-5 w-5" /> New
        </Link>
        <button type="button" className={`${tab} text-grey-500`} onClick={() => toast.show(BAG_SOON)}>
          <BagIcon className="h-5 w-5" /> Bag
        </button>
      </div>
    </nav>
  );
}
