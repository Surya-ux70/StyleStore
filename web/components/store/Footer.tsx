import Link from "next/link";
import { COMPANY_LINKS, POLICY_LINKS, SITE_NAME, SOCIAL, SUPPORT } from "@/lib/store/site";

/** Footer: shop and help links, policies, contact and social links (LLD page anatomy). Static: no data to wait for. */
export function Footer() {
  return (
    <footer className="mt-16 bg-ink pb-20 text-paper lg:pb-0">
      <div className="mx-auto grid max-w-store gap-8 px-4 py-10 sm:grid-cols-2 md:px-6 lg:grid-cols-4">
        <div>
          <p className="font-display text-2xl font-bold uppercase">{SITE_NAME}</p>
          <p className="mt-2 max-w-xs text-sm text-neutral-400">Menswear made to be worn hard. Cash on delivery and easy returns across India.</p>
        </div>
        <FooterColumn title="Shop">
          <FooterLink href="/new">New arrivals</FooterLink>
          <FooterLink href="/search">Search</FooterLink>
          <FooterLink href="/account/wishlist">Wishlist</FooterLink>
        </FooterColumn>
        <FooterColumn title="Help">
          {POLICY_LINKS.map((l) => (
            <FooterLink key={l.href} href={l.href}>
              {l.label}
            </FooterLink>
          ))}
        </FooterColumn>
        <FooterColumn title="Company">
          {COMPANY_LINKS.map((l) => (
            <FooterLink key={l.href} href={l.href}>
              {l.label}
            </FooterLink>
          ))}
          {SUPPORT.email && <FooterLink href={`mailto:${SUPPORT.email}`}>{SUPPORT.email}</FooterLink>}
          {SUPPORT.whatsapp && <FooterLink href={`https://wa.me/${SUPPORT.whatsapp}`}>WhatsApp us</FooterLink>}
          {SOCIAL.map((s) => (
            <FooterLink key={s.href} href={s.href}>
              {s.label}
            </FooterLink>
          ))}
        </FooterColumn>
      </div>
      <p className="border-t border-neutral-800 px-4 py-4 text-center text-xs text-neutral-400">Prices include GST. © {SITE_NAME}</p>
    </footer>
  );
}

function FooterColumn({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div>
      <h2 className="text-xs font-semibold tracking-widest text-neutral-400 uppercase">{title}</h2>
      <ul className="mt-3 flex flex-col gap-2 text-sm">{children}</ul>
    </div>
  );
}

function FooterLink({ href, children }: { href: string; children: React.ReactNode }) {
  const external = href.startsWith("http") || href.startsWith("mailto:");
  return (
    <li>
      {external ? (
        <a href={href} className="hover:underline" {...(href.startsWith("http") ? { target: "_blank", rel: "noopener noreferrer" } : {})}>
          {children}
        </a>
      ) : (
        <Link href={href} className="hover:underline">
          {children}
        </Link>
      )}
    </li>
  );
}
