/**
 * Shopping analytics (build plan M4; LLD section 4: GA4 event names). Events go to whichever tool is configured with public
 * environment variables: Plausible (NEXT_PUBLIC_PLAUSIBLE_DOMAIN, custom events) and/or GA4 (NEXT_PUBLIC_GA4_ID).
 * Cloudflare Web Analytics (NEXT_PUBLIC_CF_BEACON_TOKEN) counts page views only. Nothing is sent when none is set.
 * Events never carry personal data (no phone, email or address).
 */

export type AnalyticsItem = { item_id: string; item_name: string; price: number; item_variant?: string; quantity?: number };

type Plausible = (event: string, options?: { props?: Record<string, string | number> }) => void;
type Gtag = (command: "event", name: string, params: Record<string, unknown>) => void;

declare global {
  interface Window {
    plausible?: Plausible;
    gtag?: Gtag;
  }
}

/** Paise to rupees, as analytics tools expect a decimal value in the currency. */
export const rupees = (paise: number) => Math.round(paise) / 100;

export function track(name: string, params: { value?: number; items?: AnalyticsItem[]; [key: string]: unknown } = {}) {
  if (typeof window === "undefined") {
    return;
  }

  try {
    window.gtag?.("event", name, { currency: "INR", ...params });
    if (window.plausible) {
      const props: Record<string, string | number> = {};
      if (typeof params.value === "number") props.value = params.value;
      if (params.items?.length) {
        props.items = params.items.length;
        props.item_id = params.items[0].item_id;
      }

      if (typeof params.item_list_id === "string") props.list = params.item_list_id;
      window.plausible(name, { props });
    }
  } catch {
    // analytics must never break shopping
  }
}

export const analytics = {
  viewItemList: (listId: string, items: AnalyticsItem[]) => track("view_item_list", { item_list_id: listId, items: items.slice(0, 24) }),
  viewItem: (item: AnalyticsItem) => track("view_item", { value: item.price, items: [item] }),
  addToCart: (item: AnalyticsItem) => track("add_to_cart", { value: item.price * (item.quantity ?? 1), items: [item] }),
  beginCheckout: (value: number, items: AnalyticsItem[]) => track("begin_checkout", { value, items }),
  addPaymentInfo: (value: number, paymentType: string) => track("add_payment_info", { value, payment_type: paymentType }),
  purchase: (transactionId: string, value: number, items: AnalyticsItem[]) => track("purchase", { transaction_id: transactionId, value, items }),
};
