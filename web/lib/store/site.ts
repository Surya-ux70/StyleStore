/**
 * Store-wide settings shown in the footer and on policy pages. Contact details come from public environment variables
 * (see web/.env.example) so they can differ between staging and production without a code change; empty ones are hidden.
 */

export const SITE_NAME = "StyleStore";

export const SUPPORT = {
  email: process.env.NEXT_PUBLIC_SUPPORT_EMAIL || "",
  /** WhatsApp number in international form without "+", e.g. 919876543210. */
  whatsapp: process.env.NEXT_PUBLIC_SUPPORT_WHATSAPP || "",
};

export const SOCIAL: { label: string; href: string }[] = [
  { label: "Instagram", href: process.env.NEXT_PUBLIC_INSTAGRAM_URL || "" },
  { label: "YouTube", href: process.env.NEXT_PUBLIC_YOUTUBE_URL || "" },
].filter((s) => s.href);

/** The footer's policy and help pages: page-builder pages at /pages/{key} (drafts are created for each; publish them in the admin). */
export const POLICY_LINKS = [
  { href: "/pages/shipping-policy", label: "Shipping policy" },
  { href: "/pages/returns-policy", label: "Returns and exchanges" },
  { href: "/pages/privacy-policy", label: "Privacy policy" },
  { href: "/pages/terms", label: "Terms of use" },
];

export const COMPANY_LINKS = [
  { href: "/pages/about", label: "About us" },
  { href: "/pages/contact", label: "Contact us" },
];

/** Until checkout ships (M5), bag controls explain instead of adding. */
export const BAG_SOON = "The bag and checkout open soon. Save it to your wishlist for now.";
