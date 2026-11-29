import { CashIcon, ReturnIcon, TruckIcon } from "../store/icons";

/** The home page's trust bar (LLD page anatomy): cash on delivery, easy returns, delivery across India. */
export function TrustBar() {
  const items = [
    { icon: <CashIcon className="h-6 w-6" />, title: "Cash on delivery", text: "Pay when it arrives" },
    { icon: <ReturnIcon className="h-6 w-6" />, title: "Easy returns", text: "Pickup from your door" },
    { icon: <TruckIcon className="h-6 w-6" />, title: "Delivery across India", text: "Check dates for your pincode" },
  ];
  return (
    <section aria-label="Why shop with us" className="mx-auto mt-6 max-w-store border-y border-grey-200 px-4 py-6 md:px-6">
      <ul className="grid gap-4 sm:grid-cols-3">
        {items.map((item) => (
          <li key={item.title} className="flex items-center gap-3">
            {item.icon}
            <div>
              <p className="text-sm font-semibold uppercase">{item.title}</p>
              <p className="text-xs text-grey-500">{item.text}</p>
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}
