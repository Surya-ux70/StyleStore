import { formatRupees, percentOff } from "@/lib/format";

type PriceProps = {
  priceMinor: number;
  compareAtMinor?: number | null;
  size?: "sm" | "md" | "lg";
  /** "from ₹799" on cards whose variants differ in price. */
  from?: boolean;
  className?: string;
};

const sizes = { sm: "text-sm", md: "text-base", lg: "text-xl" };

/** Price with the struck-through MRP and "% off" in the sale colour when there is a saving. Screen readers hear both prices. */
export function Price({ priceMinor, compareAtMinor, size = "md", from = false, className = "" }: PriceProps) {
  const off = percentOff(priceMinor, compareAtMinor);
  return (
    <p className={`flex flex-wrap items-baseline gap-x-2 ${sizes[size]} ${className}`}>
      <span className="font-semibold">
        {from && <span className="font-normal">from </span>}
        <span className="sr-only">{off ? "Sale price " : "Price "}</span>
        {formatRupees(priceMinor)}
      </span>
      {off && compareAtMinor && (
        <>
          <s className="text-grey-500">
            <span className="sr-only">MRP </span>
            {formatRupees(compareAtMinor)}
          </s>
          <span className="font-semibold text-sale">{off}% off</span>
        </>
      )}
    </p>
  );
}
