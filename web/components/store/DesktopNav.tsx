import Link from "next/link";
import type { MenuItem } from "@/lib/store/types";

/** Top-level menu entries in the desktop top bar, with a hover/focus panel for categories that have subcategories. */
export function DesktopNav({ menu }: { menu: MenuItem[] }) {
  return (
    <ul className="flex items-center gap-6 text-sm font-semibold tracking-wide uppercase">
      <li>
        <Link href="/new" className="py-4 hover:underline">
          New
        </Link>
      </li>
      {menu.slice(0, 7).map((item) => (
        <li key={item.href} className="group relative">
          <Link href={item.href} className="py-4 hover:underline">
            {item.name}
          </Link>
          {item.children.length > 0 && (
            <ul className="invisible absolute top-full left-0 z-50 mt-4 min-w-48 border border-grey-200 bg-paper p-3 text-xs normal-case opacity-0 shadow-lg transition-opacity group-focus-within:visible group-focus-within:opacity-100 group-hover:visible group-hover:opacity-100">
              {item.children.map((child) => (
                <li key={child.href}>
                  <Link href={child.href} className="block px-2 py-2 font-medium hover:bg-grey-50">
                    {child.name}
                  </Link>
                </li>
              ))}
            </ul>
          )}
        </li>
      ))}
    </ul>
  );
}
