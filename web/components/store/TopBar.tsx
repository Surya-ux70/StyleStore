"use client";

import Link from "next/link";
import { SITE_NAME, BAG_SOON } from "@/lib/store/site";
import { useToast } from "../ui/Toast";
import { AccountMenu } from "./AccountMenu";
import { BagIcon, HeartIcon, MenuIcon, SearchIcon } from "./icons";
import { useShell } from "./ShellProvider";

const iconButton = "flex h-11 w-11 items-center justify-center";

/**
 * The sticky top bar: menu, logo, search, wishlist and bag (LLD page anatomy). On wide screens the top-level categories sit
 * in the bar (<paramref name="desktopNav"/>) and the account control shows; on phones those live in the menu drawer.
 */
export function TopBar({ desktopNav }: { desktopNav?: React.ReactNode }) {
  const { setMenuOpen, setSearchOpen } = useShell();
  const toast = useToast();

  return (
    <header className="sticky top-0 z-40 border-b border-grey-200 bg-paper/95 backdrop-blur supports-[backdrop-filter]:bg-paper/85">
      <div className="mx-auto flex h-14 max-w-store items-center gap-1 px-2 md:px-6">
        <button type="button" className={`${iconButton} lg:hidden`} onClick={() => setMenuOpen(true)} aria-label="Open menu" aria-haspopup="dialog">
          <MenuIcon />
        </button>
        <Link href="/" className="font-display text-2xl font-bold tracking-tight uppercase max-lg:absolute max-lg:left-1/2 max-lg:-translate-x-1/2">
          {SITE_NAME}
        </Link>
        <nav aria-label="Main" className="ml-8 hidden flex-1 lg:block">
          {desktopNav}
        </nav>
        <div className="ml-auto flex items-center">
          <button type="button" className={iconButton} onClick={() => setSearchOpen(true)} aria-label="Search" aria-haspopup="dialog">
            <SearchIcon />
          </button>
          <Link href="/account/wishlist" className={iconButton} aria-label="Wishlist">
            <HeartIcon />
          </Link>
          <button type="button" className={iconButton} onClick={() => toast.show(BAG_SOON)} aria-label="Bag">
            <BagIcon />
          </button>
          <div className="ml-2 hidden lg:block">
            <AccountMenu />
          </div>
        </div>
      </div>
    </header>
  );
}
