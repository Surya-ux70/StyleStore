import Link from "next/link";
import { AccountMenu } from "@/components/store/AccountMenu";
import { CustomerProvider } from "@/components/store/CustomerProvider";

export default function StoreLayout({ children }: { children: React.ReactNode }) {
  return (
    <CustomerProvider>
      <header className="sticky top-0 z-30 flex items-center justify-between border-b border-line bg-background px-4 py-3">
        <Link href="/" className="text-lg font-bold tracking-tight">
          StyleStore
        </Link>
        <AccountMenu />
      </header>
      {children}
    </CustomerProvider>
  );
}
