/** A grey placeholder of fixed shape while content loads, so nothing shifts when it arrives. */
export function Skeleton({ className = "" }: { className?: string }) {
  return <div className={`animate-shimmer bg-grey-50 ${className}`} aria-hidden="true" />;
}

/** A product card's placeholder: the 4:5 image, a title line and a price line. */
export function ProductCardSkeleton() {
  return (
    <div className="flex flex-col gap-2" aria-hidden="true">
      <Skeleton className="aspect-[4/5] w-full" />
      <Skeleton className="h-4 w-4/5" />
      <Skeleton className="h-4 w-1/3" />
    </div>
  );
}

/** A grid of card placeholders, with the same columns as the real grid. */
export function ProductGridSkeleton({ count = 8, label = "Loading products" }: { count?: number; label?: string }) {
  return (
    <div role="status" aria-label={label} className="grid grid-cols-2 gap-x-2 gap-y-6 md:grid-cols-3 md:gap-x-4 lg:grid-cols-4">
      {Array.from({ length: count }, (_, i) => (
        <ProductCardSkeleton key={i} />
      ))}
    </div>
  );
}
