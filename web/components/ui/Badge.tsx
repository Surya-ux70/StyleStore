type BadgeProps = { children: React.ReactNode; tone?: "ink" | "sale" | "paper" | "muted"; className?: string };

const tones = {
  ink: "bg-ink text-paper",
  sale: "bg-sale text-paper",
  paper: "bg-paper text-ink",
  muted: "bg-grey-50 text-grey-500",
};

/** A small uppercase label: NEW, SALE, 20% OFF, SOLD OUT. */
export function Badge({ children, tone = "ink", className = "" }: BadgeProps) {
  return <span className={`inline-block px-1.5 py-0.5 text-[10px] leading-4 font-bold tracking-wider uppercase ${tones[tone]} ${className}`}>{children}</span>;
}
