import Script from "next/script";

const PLAUSIBLE_DOMAIN = process.env.NEXT_PUBLIC_PLAUSIBLE_DOMAIN || "";
const PLAUSIBLE_SRC = process.env.NEXT_PUBLIC_PLAUSIBLE_SRC || "https://plausible.io/js/script.js";
const GA4_ID = process.env.NEXT_PUBLIC_GA4_ID || "";
const CF_BEACON = process.env.NEXT_PUBLIC_CF_BEACON_TOKEN || "";

/** Loads the configured analytics after the page is interactive (never blocking the first paint). Store pages only. */
export function AnalyticsScripts() {
  return (
    <>
      {PLAUSIBLE_DOMAIN && (
        <>
          <Script src={PLAUSIBLE_SRC} data-domain={PLAUSIBLE_DOMAIN} strategy="afterInteractive" />
          {/* Queues custom events sent before the script has loaded. */}
          <Script id="plausible-queue" strategy="afterInteractive">
            {"window.plausible = window.plausible || function () { (window.plausible.q = window.plausible.q || []).push(arguments); };"}
          </Script>
        </>
      )}
      {GA4_ID && (
        <>
          <Script src={`https://www.googletagmanager.com/gtag/js?id=${encodeURIComponent(GA4_ID)}`} strategy="afterInteractive" />
          <Script id="ga4" strategy="afterInteractive">
            {`window.dataLayer = window.dataLayer || []; window.gtag = function () { dataLayer.push(arguments); }; gtag("js", new Date()); gtag("config", ${JSON.stringify(GA4_ID)});`}
          </Script>
        </>
      )}
      {CF_BEACON && <Script src="https://static.cloudflareinsights.com/beacon.min.js" data-cf-beacon={JSON.stringify({ token: CF_BEACON })} strategy="afterInteractive" />}
    </>
  );
}
