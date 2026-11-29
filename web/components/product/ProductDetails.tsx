import ReactMarkdown from "react-markdown";
import type { OfferItem, ProductDetail } from "@/lib/store/types";
import { Accordion } from "../ui/Accordion";

const FABRIC_KEYS = ["material", "fabric", "composition", "weave", "gsm", "care", "wash_care", "washCare"];
const FIT_KEYS = ["fit", "rise", "length", "sleeve", "collar", "neck"];

/** "wash_care" or "washCare" → "Wash care". */
export function attributeLabel(key: string): string {
  const words = key.replace(/_/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

function text(value: unknown): string | null {
  if (typeof value === "string" && value.trim()) return value.trim();
  if (typeof value === "number" || typeof value === "boolean") return String(value);
  if (Array.isArray(value) && value.every((v) => typeof v === "string")) return value.join(", ");
  return null;
}

function Facts({ entries }: { entries: [string, string][] }) {
  return (
    <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
      {entries.map(([key, value]) => (
        <div key={key} className="contents">
          <dt className="text-grey-500">{attributeLabel(key)}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** Offers, description, fabric and care, fit and the other attributes, as accordions under the buy box (server-rendered for search engines). */
export function ProductDetails({ product, offers }: { product: ProductDetail; offers: OfferItem[] }) {
  const attributes = Object.entries(product.attributes ?? {})
    .map(([key, value]) => [key, text(value)] as const)
    .filter((entry): entry is readonly [string, string] => entry[1] !== null)
    .map(([key, value]) => [key, value] as [string, string]);
  const fabric = attributes.filter(([key]) => FABRIC_KEYS.includes(key));
  const fit = attributes.filter(([key]) => FIT_KEYS.includes(key));
  const other = attributes.filter(([key]) => !FABRIC_KEYS.includes(key) && !FIT_KEYS.includes(key));

  return (
    <div className="border-t border-grey-200">
      {offers.length > 0 && (
        <Accordion title="Offers">
          <ul className="flex flex-col gap-1">
            {offers.map((offer) => (
              <li key={offer.text}>{offer.text}</li>
            ))}
          </ul>
        </Accordion>
      )}
      {product.description.trim() && (
        <Accordion title="Description" defaultOpen>
          <div className="[&_li]:ml-5 [&_li]:list-disc [&_p]:mb-3 [&_strong]:font-semibold">
            <ReactMarkdown>{product.description}</ReactMarkdown>
          </div>
        </Accordion>
      )}
      {fabric.length > 0 && (
        <Accordion title="Fabric and care">
          <Facts entries={fabric} />
        </Accordion>
      )}
      {(fit.length > 0 || product.modelInfo) && (
        <Accordion title="Fit">
          {fit.length > 0 && <Facts entries={fit} />}
          {product.modelInfo && <p className={fit.length > 0 ? "mt-3" : ""}>{product.modelInfo}.</p>}
        </Accordion>
      )}
      {other.length > 0 && (
        <Accordion title="Details">
          <Facts entries={other} />
        </Accordion>
      )}
    </div>
  );
}
