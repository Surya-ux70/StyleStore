"use client";

import { useState } from "react";
import { formatRupees } from "@/lib/format";
import {
  fakePay,
  type PaymentProof,
  type RazorpayCheckout,
} from "@/lib/store/checkout";
import { Button } from "../ui/Button";
import { Sheet } from "../ui/Sheet";

/**
 * Development only (no Razorpay keys set): stands in for the Razorpay widget. "Pay" asks the API's fake gateway for a
 * payment and a valid signature, exactly what the widget would hand back; "Fail" plays a declined payment.
 */
export function FakePaySheet({
  order,
  onPaid,
  onClose,
}: {
  order: RazorpayCheckout;
  onPaid: (proof: PaymentProof) => void;
  onClose: () => void;
}) {
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const attempt = async (succeed: boolean) => {
    setBusy(true);
    try {
      const result = await fakePay(order.orderId, succeed);
      if (succeed && result.razorpaySignature) {
        onPaid({
          razorpayOrderId: result.razorpayOrderId,
          razorpayPaymentId: result.razorpayPaymentId,
          razorpaySignature: result.razorpaySignature,
        });
      } else {
        setMessage("The test payment was declined. Try again or close.");
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <Sheet open onClose={onClose} title="Test payment">
      <div className="flex flex-col gap-4 text-sm">
        <p>
          Razorpay keys are not set, so this test screen stands in for the
          payment widget. Nothing is charged.
        </p>
        <p className="text-lg font-semibold">
          {formatRupees(order.amountMinor)}
        </p>
        {message && <p className="text-sale">{message}</p>}
        <div className="flex gap-2">
          <Button className="flex-1" busy={busy} onClick={() => attempt(true)}>
            Pay (test)
          </Button>
          <Button
            className="flex-1"
            variant="secondary"
            disabled={busy}
            onClick={() => attempt(false)}
          >
            Fail
          </Button>
        </div>
      </div>
    </Sheet>
  );
}
