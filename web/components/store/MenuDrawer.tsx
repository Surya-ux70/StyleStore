"use client";

import Link from "next/link";
import { useState } from "react";
import { siblingKeys } from "@/lib/images";
import { formatIndianMobile } from "@/lib/phone";
import type { MenuItem } from "@/lib/store/types";
import { Picture } from "../ui/Picture";
import { Sheet } from "../ui/Sheet";
import { useCustomer } from "./CustomerProvider";
import { ChevronIcon, HeartIcon, SparkIcon, UserIcon } from "./icons";
import { LazyLoginSheet } from "./LazyLoginSheet";
import { useShell } from "./ShellProvider";

/**
 * The full-height menu drawer (LLD page anatomy): top-level categories with their images, each opening to its
 * subcategories; then collections and links; then the account and wishlist.
 */
export function MenuDrawer({ menu }: { menu: MenuItem[] }) {
  const { menuOpen, setMenuOpen } = useShell();
  const { customer, setCustomer, signOut } = useCustomer();
  const [expanded, setExpanded] = useState<string | null>(null);
  const [signingIn, setSigningIn] = useState(false);
  const close = () => setMenuOpen(false);

  const categories = menu.filter((m) => m.type === "category");
  const others = menu.filter((m) => m.type !== "category");

  return (
    <>
      <Sheet open={menuOpen} onClose={close} title="Menu" side="left">
        <nav aria-label="Menu" className="-mx-4 -my-4 flex flex-col">
          <Link href="/new" onClick={close} className="flex items-center gap-3 border-b border-grey-200 px-4 py-4 font-display text-lg font-semibold uppercase">
            <SparkIcon className="h-5 w-5" /> New arrivals
          </Link>

          {menu.length === 0 && <p className="px-4 py-6 text-sm text-grey-500">The menu could not be loaded. Try again in a moment.</p>}

          <ul>
            {categories.map((item) => {
              const open = expanded === item.href;
              const keys = siblingKeys(item.imageKey);
              return (
                <li key={item.href} className="border-b border-grey-200">
                  {item.children.length > 0 ? (
                    <button type="button" onClick={() => setExpanded(open ? null : item.href)} aria-expanded={open} className="flex w-full items-center gap-3 px-4 py-3 text-left">
                      <MenuThumb keys={keys} />
                      <span className="flex-1 font-semibold uppercase">{item.name}</span>
                      <ChevronIcon className={`h-4 w-4 transition-transform ${open ? "rotate-90" : ""}`} />
                    </button>
                  ) : (
                    <Link href={item.href} onClick={close} className="flex items-center gap-3 px-4 py-3">
                      <MenuThumb keys={keys} />
                      <span className="flex-1 font-semibold uppercase">{item.name}</span>
                    </Link>
                  )}
                  {open && (
                    <ul className="bg-grey-50 pb-2">
                      <li>
                        <Link href={item.href} onClick={close} className="block px-6 py-2.5 text-sm font-semibold">
                          All {item.name.toLowerCase()}
                        </Link>
                      </li>
                      {item.children.map((child) => (
                        <li key={child.href}>
                          <Link href={child.href} onClick={close} className="block px-6 py-2.5 text-sm">
                            {child.name}
                          </Link>
                        </li>
                      ))}
                    </ul>
                  )}
                </li>
              );
            })}
          </ul>

          {others.length > 0 && (
            <ul className="border-b border-grey-200 py-2">
              {others.map((item) => (
                <li key={item.href}>
                  <Link href={item.href} onClick={close} className="block px-4 py-2.5 text-sm font-medium">
                    {item.name}
                  </Link>
                </li>
              ))}
            </ul>
          )}

          <div className="flex flex-col gap-1 px-4 py-4 text-sm">
            <Link href="/account/wishlist" onClick={close} className="flex items-center gap-3 py-2">
              <HeartIcon className="h-5 w-5" /> Wishlist
            </Link>
            {customer ? (
              <div className="flex items-center gap-3 py-2">
                <UserIcon className="h-5 w-5" />
                <span className="flex-1">{customer.name ?? formatIndianMobile(customer.phone)}</span>
                <button
                  type="button"
                  className="text-sm underline"
                  onClick={async () => {
                    close();
                    await signOut();
                  }}
                >
                  Sign out
                </button>
              </div>
            ) : (
              <button
                type="button"
                className="flex items-center gap-3 py-2 text-left"
                onClick={() => {
                  close();
                  setSigningIn(true);
                }}
              >
                <UserIcon className="h-5 w-5" /> Sign in
              </button>
            )}
          </div>
        </nav>
      </Sheet>
      <LazyLoginSheet open={signingIn} onClose={() => setSigningIn(false)} onSignedIn={setCustomer} />
    </>
  );
}

function MenuThumb({ keys }: { keys: ReturnType<typeof siblingKeys> }) {
  return keys ? <Picture keys={keys} variants={["thumb"]} sizes="48px" alt="" className="h-12 w-12 shrink-0" ratio="aspect-square" /> : <span className="h-12 w-12 shrink-0 bg-grey-50" aria-hidden="true" />;
}
