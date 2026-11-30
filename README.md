# StyleStore

Men's styling and clothing store: mobile-first storefront, admin panel with photo upload, checkout with Razorpay and cash on delivery. Working name; the brand name is not decided yet.

**Stack:** ASP.NET Core (.NET 10) API and worker, PostgreSQL 17, Next.js (App Router, TypeScript, Tailwind), Cloudflare R2 for photos, Docker Compose for hosting.

The full design (HLD and LLD) and the milestone-by-milestone build plan live in Claude documents:

- Build plan: https://claude.ai/artifact/Se1hjuLAnT8rKBQNWcM2Kr
- HLD + LLD (database, API contracts, flows): https://claude.ai/artifact/BXM1ukje3tbYkTTEfo6E24

## Status

**M0 (project setup), M1 (database and catalog API), M2 (authentication), M3 (admin panel and photo upload), M4 (storefront) and M5 (bag, checkout, Razorpay and COD) are done.** Next is **M6: orders, shipping, returns and GST invoices** (see the build plan).

M5 gives you: the bag (a guest bag kept by the `ss_cart` cookie and merged into the customer's bag at sign-in; live prices and stock on every change; the drawer on every page and `/bag` with size change, quantity, remove, move to wishlist, free-delivery bar, coupon field and price breakdown), coupons (percent with a cap, flat, free delivery, buy X get Y; minimum order, dates, total and per-customer limits; admin Coupons page with pause and a usage report), store settings in admin (delivery fee rule, default free from ₹999 and ₹79 below; COD rules: COD limit, fee, refused-delivery block, orders per phone per day, confirmation for big or first COD orders), saved addresses (`/account/addresses`, pincode fills city and state), GST per line from configuration (5% for clothing and footwear up to ₹2,500 a piece, 18% above and for everything else; confirm with your accountant), and checkout: `/checkout` (sign in by OTP, address and delivery estimate, pay online first, then COD) → `POST /checkout/sessions` (re-prices on the server, checks the pincode and COD rules, holds stock for 15 minutes with the conditional UPDATE, creates the Razorpay order; `Idempotency-Key` required) → Razorpay Checkout → `POST /checkout/sessions/{id}/confirm` (signature checked with the key secret) → one order in one transaction (`SS-000123`, item snapshots, stock committed, bag emptied, coupon counted, `OrderPlaced` → SMS and email) → `/checkout/success`. The signed Razorpay webhook and the jobs `ReconcilePayments` (15 min), `ReleaseExpiredReservations` (1 min), `CancelUnconfirmedCod` (15 min) and `CleanupExpiredCarts` (daily) cover the rest; a payment that arrives after the stock is gone is refunded in full with an apology.

M5 acceptance was checked on a copy of the M4 database with the API, worker and a fresh web build running, using the built-in fake Razorpay (no keys yet):
- A UPI payment and a card payment, each confirmed twice at the same moment, made exactly one order each (SS-000011 and SS-000012), with the payment marked captured with its method.
- Paying and closing the browser: the signed `payment.captured` webhook alone made the order within 1 s (the worker's FinalizeCheckout job). A lost webhook is caught by the 15-minute reconciliation (covered by tests).
- Two shoppers starting checkout for the last unit at the same moment: one got it, the other saw "Classic Bomber Jacket (XL) just sold out"; stock stayed at 1 on hand, 1 reserved.
- COD on ₹1,299 with a ₹1,000 COD limit was refused with "Cash on delivery is available on orders up to ₹1,000. Please pay online."; pincode 900001 was refused with "We don't deliver to 900001 yet."
- Tampering: a claimed total of ₹1 gave PRICE_CHANGED; extra price fields were ignored and the order was charged the server's ₹1,299.
- In Chrome on a phone: product page → Add to bag → drawer → Checkout → OTP sign-in → new address (delivery by Wed 2 Dec – Thu 3 Dec) → test payment → "Your order is placed" for SS-000015, with the bag empty afterwards.
- Found and fixed during the checks: the worker could not start because the customer directory and SMS sender were registered only in the API (a test now builds every worker service), and in Development the fake gateway now shares its payments between the API and the worker through a file so webhooks and reconciliation work locally.
- Still to do with real accounts: run the same checks in Razorpay test mode once keys are set (`Razorpay__KeyId`, `Razorpay__KeySecret`, `Razorpay__WebhookSecret`), and add the DLT template IDs for order SMS.

M4 gives you: the mobile-first store (offer strip, sticky top bar, menu drawer, phone tab bar, footer), the home page from the page builder (hero with phone and desktop photos, category tiles, product rails, offer banners, image grids, text), category and collection listings and New arrivals (2 / 3 / 4 columns, hover or swipe to the second photo, quick add, Filter and Sort sheets with live counts, filters in the URL, infinite scroll with Load more), the product page (swipeable gallery with full-screen pinch zoom, colour swatches that switch photos and the URL, live price and stock, size guide, sticky Add to bag and Buy now, pincode check with delivery dates and COD, offers and details), search (overlay with recent searches and suggestions, results page, no-results help), the wishlist and back-in-stock alerts, the about, contact and policy pages, and analytics events. New API: `GET /catalog/listings/{slug}`, `GET /shipping/serviceability` (a fake provider until Shiprocket in M5), `/account/wishlist` and `POST /account/stock-alerts` (emailed by the worker). Until M5, Add to bag and the bag icon say the bag opens soon; reviews and "complete the look" arrive with M7.

M4 acceptance was checked on a fresh database: 60 seeded products, 21 of them with real photos made by the worker (50 photos ready in 43 s), a published home page, and the web app built with the API reachable so every store page was prerendered (home, New arrivals, 10 listings, 24 products, policy pages; all served as static cache hits).
- Page source of a product page has the title (in the h1), the price (₹1,199) and the description.
- In Chrome on a phone, filtering shirts by size M and then sorting by price kept the filter: the URL was `/collections/shirts?size=M&sort=price_asc`, prices were ascending, and the same URL in a new tab showed the same filter and sort.
- Keyboard and screen readers: the skip link comes first, focus is visible, sheets keep focus inside and give it back on Escape; axe (WCAG 2.1 A/AA) found no problems on the home, listing, product, search and policy pages; Lighthouse accessibility is 100 on each.
- Speed (phone, slow 4G: 150 ms, 1.6 Mbit/s, 4x slower CPU, Lighthouse with applied throttling): Largest Contentful Paint 1.9 s on home, 1.9 s on the listing and 2.2 s on the product page, with no layout shift (CLS 0). Lighthouse's default simulated mode estimates 3.0-3.4 s because it charges the whole script download to LCP: 163-171 KB gzip per route, about 150 KB of which is the Next.js and React runtime (budget 170 KB). WebPageTest needs a public URL, so it waits for staging.
- Renaming a product reached its static page through the worker's revalidation in 2 s.
- Found and fixed during the checks: a page-size constant imported from a client module made server-rendered listings empty (a test now guards that boundary), and the rupee sign was pulling in an 84 KB font file on every page with prices.

M3 gives you: the admin panel at `/admin` (sidebar by role, dashboard with low stock and failed jobs), products (list with bulk publish, four-tab editor with Markdown, the type's attribute form, colours, the colour x size matrix and preview), photo upload straight to storage with progress (three at a time) and the worker making AVIF and WebP sizes with NetVips, bulk photo upload by file name, bulk product and stock CSV import with a dry run, inventory with reasons and thresholds, categories (drag-and-drop tree), collections (hand-picked or by rules), brands, size charts and product types, the homepage and campaign page builder with schedules and preview, the menu and offer strip editor, the media library, admin users and the audit log. Behind it: a background job queue with retries, recurring jobs and storefront revalidation, and the Content module (`content.pages`). Acceptance was checked on a fresh database with the real API and worker: "Oxford Shirt" in Navy and White, S-XXL, with 6 photos per colour (all ready about 13 s after upload); published, it was in the listing after 16 s with card and hover images; a renamed PDF was rejected and shown as failed; a new hero banner showed on the home page about a second after publishing; and a Support user got 403 editing a price. The storefront pages themselves arrive in M4, so the "staging storefront" checks were made through the API the storefront will use.

M2 gives you: customer sign-in with mobile number and SMS code (sessions in the database, CSRF protection, profile), admin sign-in with password and an authenticator app (forced setup with recovery codes, lockout, new-device emails, password reset), the four admin roles with a permission on every admin endpoint, owner-only admin user management, an audit log that every admin write must fill, email sent by the worker, and the sign-in screens. Acceptance was checked on a fresh database: a customer signs in with a phone and code, an admin without two-factor reaches nothing until setup is done, and a Support user gets 403 on owner-only areas. Two checks wait for later milestones: "the bag survives sign-in" needs the cart (M5; the merge hook is in place), and "Support cannot edit a price" was checked in M3.

M1 gives you: the PostgreSQL schema (catalog, inventory, platform) with migrations, a seed command, the outbox worker that builds filter facets, and the public catalog API (listing, filters, facets, search with typo tolerance, product page, live availability, suggest, navigation) with caching, rate limiting and standard error responses. Acceptance was checked on a fresh database: the shirts, size M, black, cheapest-first query returns the right products in about 8 ms, facet counts match the listings, and searching "jens" finds jeans.

## Run it locally

You need: .NET 10 SDK, Node.js 22, Docker (for Postgres), Git.

```bash
# 1. Configuration
cp .env.example .env
# put a secret in Auth__OtpHmacKey in .env (the API will not start without it):  openssl rand -base64 48
cp web/.env.example web/.env.local

# 2. Local services (Postgres on :5432, Mailpit inbox on http://localhost:8025)
docker compose -f deploy/docker-compose.dev.yml up -d

# 3. API on http://localhost:5080  (terminal 1)
dotnet run --project src/StyleStore.Api

# 4. Worker  (terminal 2)
dotnet run --project src/StyleStore.Worker

# 5. Web on http://localhost:3000  (terminal 3)
cd web && npm install && npm run dev
```

In Development the API reads the repo's `.env` itself (real environment variables win), so `ConnectionStrings__Default` is picked up without extra steps. Without Docker, point it at any PostgreSQL 17 server.

Check it works:

- http://localhost:5080/api/health returns `{"status":"ok",...}` (liveness, never touches the database)
- http://localhost:5080/api/health/ready returns `{"status":"ok","database":"ok"}`, or 503 `{"status":"unavailable","database":"down"}` when PostgreSQL is unreachable
- http://localhost:5080/api/v1/catalog/ping returns `{"module":"catalog","status":"ok"}`
- http://localhost:5080/api/v1/catalog/products?category=shirts&size=M&colour=black&sort=price_asc lists products (filters: `category`, `collection`, `q`, `size`, `colour`, `fit`, `priceMin`, `priceMax` in paise; `sort`: `newest`, `price_asc`, `price_desc`, `popular`; `limit` up to 60; `cursor` from `nextCursor`). Run the worker once after seeding so the filters have data
- http://localhost:5080/api/v1/catalog/facets?category=shirts returns filter counts for the same filters
- http://localhost:5080/api/v1/catalog/listings/shirts returns what a listing page shows above the grid: `kind` (category or collection), `title`, the `breadcrumb` of parent categories and the subcategory `children` that have products (404 for an unknown slug)
- http://localhost:5080/api/v1/catalog/products/{slug} returns the product page data; /api/v1/catalog/products/{id}/availability returns live price and stock (`in_stock`, `low` with a `left` count, or `out`)
- http://localhost:5080/api/v1/shipping/serviceability?pincode=560001 returns `{pincode, serviceable, cod, etaFrom, etaTo, city, state, stateCode}` for the product page's pincode check. Until Shiprocket arrives (M5) a built-in fake answers by postal area: pincodes starting with 9 are not serviceable and pincodes ending in 99 have no COD. Answers are kept in `shipping.pincodes` for 24 hours
- http://localhost:5080/api/v1/search/suggest?q=jea returns up to 8 product and category suggestions; http://localhost:5080/api/v1/content/navigation returns the menu (categories, then collections)
- http://localhost:3000 is the store (run the worker once after seeding so listings have their filters); http://localhost:3000/admin is the admin panel (create the first admin below)

## Checks (same as CI)

```bash
dotnet build StyleStore.sln -c Release
dotnet test StyleStore.sln -c Release
dotnet format StyleStore.sln --verify-no-changes
cd web && npm run lint && npx tsc --noEmit && npm test && npm run build
```

### Integration tests

`tests/StyleStore.IntegrationTests` runs against a real PostgreSQL server; no Docker or Testcontainers. Set `TEST_CONNECTION_STRING` (see `.env.example`) to a server whose role may `CREATE DATABASE`. Each test run creates a throwaway database `stylestore_test_<guid>`, installs `pg_trgm` and `pgcrypto`, and drops it at the end. In GitHub Actions the same variable points at a `postgres:17` service container.

```powershell
$env:TEST_CONNECTION_STRING = "Host=...;Port=5432;Database=...;Username=...;Password=...;SSL Mode=Require"
dotnet test tests/StyleStore.IntegrationTests
```

### Database migrations

One EF Core context (`CommerceDbContext`), one PostgreSQL schema per module, one migration history. Migrations live in `src/StyleStore.Migrations` because that project references every module. Each module contributes its tables through an `IModelContribution`; a new module must be added to `CommerceDbContextFactory.Contributions()` (a test fails if the API and the factory disagree).

```bash
dotnet tool restore                                   # installs the pinned dotnet-ef
dotnet ef migrations add <Name> --project src/StyleStore.Migrations --output-dir Migrations
dotnet ef database update --project src/StyleStore.Migrations   # uses ConnectionStrings__Default from .env
```

### Signing in locally (customers)

With `Sms__Provider=Console` (the default in `.env.example`) no real SMS is sent: the code is printed in the API log as `[DEV SMS] ... OTP=123456`. The flow, under `/api/v1/auth`: `GET /csrf` (returns a token and sets the `ss_csrf` cookie), then `POST /otp/request {"phone":"98765 43210"}` and `POST /otp/verify {"requestId":"...","code":"123456"}`, both with the token in an `X-CSRF-Token` header. Verify sets the `ss_session` cookie (HTTP-only, SameSite=Lax, 30 days, renewed on use) and returns the customer. `GET /me` and `PATCH /me` (name, email, savedSizes) need that cookie; `POST /logout` ends it. Every POST, PATCH and DELETE needs the CSRF header. Cookies are `Secure` except in Development; override with `Auth__CookieSecure`. In staging and production set `Sms__Provider=Msg91` with its key and DLT template, or the API refuses to start.

With that cookie, `/api/v1/account/wishlist` lists saved products as cards (`GET`, newest first; products no longer sold come back with `product: null`), `POST {productId}` saves one and `DELETE /{productId}` removes it. `POST /api/v1/account/stock-alerts {variantId}` asks to hear when a sold-out size is back; the alert is emailed, so a customer without an email gets a validation error on `email` and the store asks for it. The worker's `NotifyBackInStock` job checks every minute and emails each waiting customer once.

### First admin

```bash
ADMIN_PASSWORD='at least 12 characters' dotnet run --project src/StyleStore.Api -- create-admin --email you@example.com --role Owner
```

Leave out `ADMIN_PASSWORD` to be asked for it (twice, hidden). The command migrates the database first and works in every environment. Two-factor sign-in is set up on the first login at `/admin`; every later admin is invited by an owner.

### Admin sign-in

Under `/api/v1/admin/auth` (each POST needs the `X-CSRF-Token` header): `POST /login {email, password}` returns `{challengeId, needsTotpSetup}`. On the first sign-in, `POST /totp/setup {challengeId}` returns the `otpauth://` link for the QR code, the secret and 10 recovery codes, and `POST /totp/confirm {challengeId, code}` switches two-factor on and signs in. After that, `POST /totp/verify {challengeId, code}` takes the authenticator code or a recovery code. The `ss_admin` cookie (HTTP-only, SameSite=Strict) lasts 8 hours, or 30 minutes without use. Five wrong passwords or codes lock the account for 15 minutes. `GET /me` returns the role and permissions; `POST /logout`; `POST /password/forgot` and `/password/reset` handle forgotten passwords (the link is emailed by the worker; with `Email__Provider=Console` it appears in the worker log). `Auth__TotpEncryptionKey` (base64 of 32 bytes) encrypts the authenticator secrets.

### Caching and rate limits

Public catalog reads (listing, facets, product page, suggest, navigation) are cached in the API for `Caching__PublicSeconds` (default 60; 0 turns it off) and sent with `Cache-Control: public, max-age=60, stale-while-revalidate=300` and an `ETag` (a matching `If-None-Match` gets a 304). Availability (live stock) and errors are never cached. When the worker rebuilds a product's facets it sends a PostgreSQL `NOTIFY catalog_changed`, and the API evicts everything cached under the `catalog` tag, so run the worker alongside the API. Public catalog GETs are limited to `RateLimit__PermitPerMinute` (default 120) per IP; the answer is a 429 problem with `Retry-After`. Every error is RFC 7807 problem details with a stable `code` (`VALIDATION_FAILED`, `NOT_FOUND`, `RATE_LIMITED`, `INTERNAL_ERROR`, ...).

### Photos and background jobs

In Development photos are stored in a local folder (`Storage__Provider=Local`, default `stylestore-storage`, or `Storage__LocalRoot`): the browser uploads to `/api/v1/dev-storage/...` with a signed token and processed sizes are served at `/media/{key}`, both through the Next.js rewrite. In staging and production set the `R2__*` settings (`.env.example`): the browser uploads straight to R2 with a presigned URL and photos are served from `R2__MediaPublicBaseUrl`. The web image needs the same domain at build time (`NEXT_PUBLIC_MEDIA_BASE_URL`, see `web/.env.example`).

The worker does the slow work through the job queue (`platform.jobs`): `ProcessImage` (AVIF and WebP sizes, at most two at once), `RebuildFacets`, `RefreshCollections` (rule collections; also hourly), `ContentSchedule` (scheduled blocks; every minute) and `RevalidatePages` (tells Next.js which pages to refresh; set `Revalidate__Url` and `Revalidate__Secret`). Failed jobs are retried with backoff; owners see them on the dashboard and through `GET /api/v1/admin/jobs` (retry with `POST /api/v1/admin/jobs/{id}/retry`). Run the worker whenever you upload photos or publish.

### The storefront

Store pages (`web/app/(store)`): `/` (home, from the page builder), `/collections/[slug]` (category or collection), `/new`, `/products/[slug]` (`?colour=navy` picks a colour; the canonical link is the bare URL), `/search?q=` (not indexed), `/pages/[slug]` (about, contact, policies and campaign pages) and `/account/wishlist`. Home, listings, products and pages are static: Next.js keeps them until the worker's `RevalidatePages` job refreshes their tags (`home`, `page:{key}`, `navigation`, `catalog`, `product:{id}`), and the browser fetches live price and stock, filtered listings, suggestions, the pincode check and the wishlist from the API.

The web build prerenders store pages when it can reach the API (`API_INTERNAL_URL`; in `deploy-staging.yml` set the repository variable `BUILD_API_URL`, for example the running staging API). Without it, as in CI, the build still succeeds: the parts that need data show a skeleton in the prerendered page and render on the first request, and the build log prints "Unexpected cache miss" notices for them. Product and listing pages that were not prerendered are rendered on their first visit and kept.

The about, contact and policy pages are created as drafts with placeholder text in [brackets]: edit and publish them under Admin > Homepage > Pages (the footer links to them). Public settings are compiled into the web image at build time (`web/.env.example`): `NEXT_PUBLIC_SITE_URL` (canonical links; set the `SITE_URL` repository variable), footer contacts and social links, and analytics: Plausible (`NEXT_PUBLIC_PLAUSIBLE_DOMAIN`, custom events), GA4 (`NEXT_PUBLIC_GA4_ID`) and/or Cloudflare Web Analytics (`NEXT_PUBLIC_CF_BEACON_TOKEN`, page views). Events use GA4 names (`view_item_list`, `view_item`, `add_to_cart`, `begin_checkout`, `add_payment_info`, `purchase`) and carry no personal data.

### Bag, checkout and payments

Without Razorpay keys (Development only) the API uses a built-in fake gateway: checkout shows a "Test payment" sheet instead of the Razorpay widget, and `POST /api/v1/dev/payments/pay` plays the payment. Production and staging refuse to start without `Razorpay__KeyId`, `Razorpay__KeySecret` and `Razorpay__WebhookSecret`. In the Razorpay dashboard turn on auto-capture and add the webhook `https://<site>/api/v1/webhooks/razorpay` with the events payment.captured, payment.failed, order.paid, refund.processed and refund.failed. Order SMS need their DLT template IDs (`Sms__OrderPlacedTemplateId` and the others in `.env.example`); until then only email goes out for them. GST rates can be changed with `Tax__...` settings (see `.env.example`).

### Sample data

```bash
dotnet run --project src/StyleStore.Api -- seed                  # migrates, then seeds an empty catalog
dotnet run --project src/StyleStore.Api -- seed --reset          # wipes catalog, inventory and outbox data, then re-seeds
dotnet run --project src/StyleStore.Api -- seed --seed 42        # different (but reproducible) random data
```

Creates 6 categories x 10 products (60), 2-4 colours each, letter, waist or UK shoe sizes, random stock (about 12% out of stock, 18% low), placeholder image keys, 3 collections, one size chart per category, valid EAN-13 barcodes and a `ProductChanged` outbox event per product (the worker's outbox dispatcher runs the FacetProjector for each one, so start the worker after seeding to build the filter facets). The same random seed always gives the same catalog. It never runs in Production (or when `ASPNETCORE_ENVIRONMENT` is unset) and does nothing if products already exist unless you pass `--reset`.

## Repository layout

```
src/
  StyleStore.Api/            HTTP API (health, CORS, rate limiting, JSON logs, correlation id)
  StyleStore.Worker/         Background worker: outbox dispatcher, job runner (photos, facets, revalidation, schedules)
  Modules/Notifications/     Email (Resend, or the log in development) sent from SendEmail outbox events
  Modules/Catalog/           Catalog tables, the public catalog API and the catalog admin API
  Modules/Inventory/         inventory schema: stock, reservations, movements
  Modules/Platform/          platform schema: outbox, job queue, idempotency keys, audit log
  Modules/Identity/          identity schema: customers and admins, sign-in, sessions, roles
  Modules/Imaging/           ProcessImage job: photo sizes with NetVips
  Modules/Content/           content schema: page-builder pages, navigation and offers
  Modules/Shipping/          shipping schema: pincode serviceability (fake provider until Shiprocket in M6)
  Modules/Pricing/           pricing schema: coupons and redemptions, delivery fee rule, GST calculator, admin coupons
  Modules/Cart/              cart schema: the bag, guest cookie, merge at sign-in, coupon on the bag
  Modules/Orders/            orders schema: checkout sessions, COD policy, FinalizeCheckout, order messages, checkout jobs
  Modules/Payments/          payments schema: Razorpay client and fake, payment and refund records, webhook
  Shared/StyleStore.SharedKernel/   Money (integer paise), Result, IClock, DotEnv
  Shared/StyleStore.Persistence/    CommerceDbContext, NpgsqlDataSource, readiness check
  Shared/StyleStore.Web/            Problem details with stable codes, public rate limit, response caching and ETags
  StyleStore.Migrations/            EF Core migrations and the design-time context factory
tests/StyleStore.UnitTests/  xUnit tests
web/                         Next.js storefront and /admin
  app/(store)/               store pages; app/admin/ the admin panel
  components/ui/             store design system (button, chip, sheet, price, picture, toast, ...)
  components/blocks|listing|product|store/   home blocks, listing grid and sheets, product page, shell and account
  components/bag|checkout|account/          bag drawer and page, checkout and success pages, addresses
  lib/store/                 store data: cached server fetches, browser fetches, filter URL state, types
deploy/                      docker-compose.dev.yml (local), docker-compose.yml + Caddyfile (server)
.github/workflows/           ci.yml, deploy-staging.yml (manual)
```

Rules that apply to every change are in `CLAUDE.md`.

## What was verified when M0 was built

Built and run in a sandbox without Docker, NuGet or GitHub access:

- API, worker, catalog module and shared kernel compile with zero warnings (warnings are errors); the API was started and `/api/health`, `/api/v1/catalog/ping`, correlation-id handling and JSON logging were checked.
- Money and Result logic was checked with a throwaway console app (8 of 8 cases pass).
- The web app installs, passes `eslint`, builds in standalone mode and serves `/`, `/admin` and `/healthz`.
- All YAML files parse.

**Not run yet, so check on your machine or in the first CI run:**

- `tests/StyleStore.UnitTests` (needs the xUnit packages from NuGet; it mirrors the 8 checks above).
- The three Dockerfiles and `deploy/docker-compose.yml` (no Docker in the sandbox).
- `deploy-staging.yml` (needs a server and these secrets: `STAGING_HOST`, `STAGING_USER`, `STAGING_SSH_KEY`).
- The OpenAPI document and the generated web API client (still to do; the database health check was added and tested in M1).
