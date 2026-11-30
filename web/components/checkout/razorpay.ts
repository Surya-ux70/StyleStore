import type { PaymentProof, RazorpayCheckout } from "@/lib/store/checkout";

type RazorpayOptions = {
  key: string;
  amount: number;
  currency: string;
  name: string;
  order_id: string;
  prefill: { name?: string; contact?: string; email?: string };
  theme: { color: string };
  handler: (response: {
    razorpay_payment_id: string;
    razorpay_order_id: string;
    razorpay_signature: string;
  }) => void;
  modal: { ondismiss: () => void; confirm_close: boolean };
};

type RazorpayInstance = {
  open: () => void;
  on: (
    event: "payment.failed",
    handler: (response: { error?: { description?: string } }) => void,
  ) => void;
};

declare global {
  interface Window {
    Razorpay?: new (options: RazorpayOptions) => RazorpayInstance;
  }
}

const SCRIPT = "https://checkout.razorpay.com/v1/checkout.js";

let loading: Promise<void> | null = null;

/** Loads Razorpay Checkout once, on demand (it is only needed when the shopper pays). */
export function loadRazorpay(): Promise<void> {
  if (typeof window !== "undefined" && window.Razorpay)
    return Promise.resolve();
  loading ??= new Promise<void>((resolve, reject) => {
    const script = document.createElement("script");
    script.src = SCRIPT;
    script.async = true;
    script.onload = () => resolve();
    script.onerror = () => {
      loading = null;
      reject(new Error("Razorpay could not be loaded"));
    };
    document.body.appendChild(script);
  });
  return loading;
}

export type PaymentResult =
  | { kind: "paid"; proof: PaymentProof }
  | { kind: "dismissed" }
  | { kind: "failed"; reason: string };

/**
 * Opens Razorpay Checkout for the order (LLD section 9 step 4; Razorpay lists UPI first for Indian shoppers). Resolves when
 * the shopper pays (with the payment id and signature to confirm on the server), closes the widget, or the payment fails.
 */
export async function payWithRazorpay(
  order: RazorpayCheckout,
): Promise<PaymentResult> {
  await loadRazorpay();
  return new Promise<PaymentResult>((resolve) => {
    // After a failed attempt the widget stays open so the shopper can try another way; only closing it ends the flow.
    let failure: string | null = null;
    const widget = new window.Razorpay!({
      key: order.keyId,
      amount: order.amountMinor,
      currency: order.currency,
      name: order.name,
      order_id: order.orderId,
      prefill: {
        name: order.prefill.name ?? undefined,
        contact: order.prefill.contact,
        email: order.prefill.email ?? undefined,
      },
      theme: { color: "#000000" },
      handler: (response) =>
        resolve({
          kind: "paid",
          proof: {
            razorpayOrderId: response.razorpay_order_id,
            razorpayPaymentId: response.razorpay_payment_id,
            razorpaySignature: response.razorpay_signature,
          },
        }),
      modal: {
        ondismiss: () =>
          resolve(
            failure
              ? { kind: "failed", reason: failure }
              : { kind: "dismissed" },
          ),
        confirm_close: true,
      },
    });
    widget.on("payment.failed", (response) => {
      failure = response.error?.description ?? "The payment failed.";
    });
    widget.open();
  });
}
