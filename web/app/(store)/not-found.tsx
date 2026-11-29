import Link from "next/link";
import { buttonClasses } from "@/components/ui/Button";

/** A missing product, listing or page inside the store: keeps the shell and offers a way on. */
export default function StoreNotFound() {
  return (
    <div className="mx-auto flex max-w-store flex-col items-center gap-4 px-4 py-24 text-center">
      <p className="font-display text-6xl font-bold">404</p>
      <h1 className="font-display text-2xl font-bold uppercase">This page is not here</h1>
      <p className="max-w-md text-grey-500">It may have sold out or moved. Try the newest styles or search for what you need.</p>
      <div className="flex gap-3">
        <Link href="/new" className={buttonClasses("primary")}>
          New arrivals
        </Link>
        <Link href="/search" className={buttonClasses("secondary")}>
          Search
        </Link>
      </div>
    </div>
  );
}
