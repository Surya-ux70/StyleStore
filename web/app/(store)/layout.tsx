import { Suspense } from "react";
import { BagDrawer } from "@/components/bag/BagDrawer";
import { BagProvider } from "@/components/bag/BagProvider";
import { AnalyticsScripts } from "@/components/store/AnalyticsScripts";
import { BottomTabs, Tabs } from "@/components/store/BottomTabs";
import { CustomerProvider } from "@/components/store/CustomerProvider";
import { DesktopNav } from "@/components/store/DesktopNav";
import { Footer } from "@/components/store/Footer";
import { MenuDrawer } from "@/components/store/MenuDrawer";
import { OfferStrip } from "@/components/store/OfferStrip";
import { SearchOverlay } from "@/components/store/SearchOverlay";
import { ShellProvider } from "@/components/store/ShellProvider";
import { TopBar } from "@/components/store/TopBar";
import { WishlistProvider } from "@/components/store/WishlistProvider";
import { ToastProvider } from "@/components/ui/Toast";
import { getNavigation } from "@/lib/store/server";

// Each part that waits for the menu sits in its own <Suspense>: with the API reachable at build time they are part of
// the prerendered page; without it they render per request (see lib/store/server.ts).
async function Offers() {
  const { offers } = await getNavigation();
  return <OfferStrip offers={offers} />;
}

async function Sheets() {
  const { menu } = await getNavigation();
  return (
    <>
      <MenuDrawer menu={menu} />
      <SearchOverlay menu={menu} />
    </>
  );
}

async function NavLinks() {
  const { menu } = await getNavigation();
  return <DesktopNav menu={menu} />;
}

/** The store shell (LLD page anatomy): offer strip, sticky top bar, page, footer, phone tab bar, menu drawer and search. */
export default function StoreLayout({
  children,
}: {
  children: React.ReactNode;
}) {
  return (
    <CustomerProvider>
      <ToastProvider>
        <WishlistProvider>
          <BagProvider>
            <ShellProvider>
              <a
                href="#main"
                className="sr-only z-50 bg-ink px-4 py-2 text-paper focus:not-sr-only focus:fixed focus:top-2 focus:left-2"
              >
                Skip to content
              </a>
              <Suspense fallback={null}>
                <Offers />
              </Suspense>
              <TopBar
                desktopNav={
                  <Suspense fallback={null}>
                    <NavLinks />
                  </Suspense>
                }
              />
              <main id="main" className="flex-1">
                {children}
              </main>
              <Footer />
              <Suspense fallback={<Tabs pathname={null} />}>
                <BottomTabs />
              </Suspense>
              {/* Until the menu arrives the sheets still open, just without categories. */}
              <Suspense
                fallback={
                  <>
                    <MenuDrawer menu={[]} />
                    <SearchOverlay menu={[]} />
                  </>
                }
              >
                <Sheets />
              </Suspense>
              <BagDrawer />
              <AnalyticsScripts />
            </ShellProvider>
          </BagProvider>
        </WishlistProvider>
      </ToastProvider>
    </CustomerProvider>
  );
}
