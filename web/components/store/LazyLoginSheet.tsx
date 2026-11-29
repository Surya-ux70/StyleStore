"use client";

import dynamic from "next/dynamic";
import type { ComponentProps } from "react";
import type { LoginSheet } from "./LoginSheet";

// The sign-in sheet (phone number, OTP input) is only downloaded when it is first opened, keeping it out of every page's
// first JavaScript.
const Sheet = dynamic(() => import("./LoginSheet").then((m) => m.LoginSheet), { ssr: false });

/** LoginSheet, loaded on demand. Same props. */
export function LazyLoginSheet(props: ComponentProps<typeof LoginSheet>) {
  return props.open ? <Sheet {...props} /> : null;
}
