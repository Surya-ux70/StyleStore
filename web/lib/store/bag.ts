/**
 * The bag. Until the cart API ships (M5) adding explains instead of failing: the controls, size checks and analytics hooks
 * are in place so M5 only has to implement addToBag (POST /api/v1/cart/items) and the bag count.
 */

import { BAG_SOON } from "./site";

export const BAG_READY = false;

export class BagNotReadyError extends Error {
  constructor() {
    super(BAG_SOON);
    this.name = "BagNotReadyError";
  }
}

/** Adds one of the variant to the bag. Throws BagNotReadyError until M5. */
export async function addToBag(variantId: string, quantity = 1): Promise<void> {
  void variantId;
  void quantity;
  throw new BagNotReadyError();
}
