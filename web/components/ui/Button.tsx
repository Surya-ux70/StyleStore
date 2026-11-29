import Link from "next/link";
import type { AnchorHTMLAttributes, ButtonHTMLAttributes, ComponentProps } from "react";

type Variant = "primary" | "secondary" | "ghost";
type Size = "md" | "lg";

const base =
  "inline-flex items-center justify-center gap-2 font-semibold uppercase tracking-wide transition-colors disabled:cursor-not-allowed disabled:opacity-50 focus-visible:outline-2 focus-visible:outline-offset-2";

const variants: Record<Variant, string> = {
  primary: "bg-ink text-paper hover:bg-neutral-800",
  secondary: "border border-ink bg-paper text-ink hover:bg-grey-50",
  ghost: "text-ink underline-offset-4 hover:underline",
};

const sizes: Record<Size, string> = {
  md: "h-11 px-5 text-sm",
  lg: "h-12 px-6 text-sm",
};

export function buttonClasses(variant: Variant = "primary", size: Size = "md", block = false, extra = ""): string {
  return [base, variants[variant], variant === "ghost" ? "h-auto px-0" : sizes[size], block ? "w-full" : "", extra].filter(Boolean).join(" ");
}

type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant; size?: Size; block?: boolean; busy?: boolean };

/** The store's button: black (primary), outlined (secondary) or a text link look (ghost). Sharp corners, uppercase. */
export function Button({ variant = "primary", size = "md", block = false, busy = false, className = "", type = "button", disabled, children, ...props }: ButtonProps) {
  return (
    <button type={type} className={buttonClasses(variant, size, block, className)} disabled={disabled || busy} aria-busy={busy || undefined} {...props}>
      {busy && <span className="h-4 w-4 animate-spin rounded-full border-2 border-current border-t-transparent" aria-hidden="true" />}
      {children}
    </button>
  );
}

type LinkProps = Omit<ComponentProps<typeof Link>, "className"> & AnchorHTMLAttributes<HTMLAnchorElement> & { variant?: Variant; size?: Size; block?: boolean; className?: string };

/** A link that looks like a button. */
export function ButtonLink({ variant = "primary", size = "md", block = false, className = "", ...props }: LinkProps) {
  return <Link className={buttonClasses(variant, size, block, className)} {...props} />;
}
