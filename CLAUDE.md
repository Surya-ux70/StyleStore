# Working rules for this repository

Read this before changing anything. Full detail is in the Build Plan and the LLD (links in README.md).

## Locked decisions
- Backend: ASP.NET Core on .NET 10, minimal APIs, modular monolith (`src/Modules/<Module>`); one schema per module in PostgreSQL 17.
- Data: EF Core + Npgsql for writes and migrations; Dapper for hot read queries.
- Money is integer paise (`Money`), INR only. Times are UTC. Never use floating point for prices.
- API: REST under `/api/v1`, JSON camelCase, RFC 7807 problem details with a stable `code`, cursor pagination, `Idempotency-Key` on checkout and returns.
- Auth: HTTP-only cookie sessions. Customers use mobile number + OTP. Admins use email + password + TOTP, with a separate cookie.
- Frontend: Next.js App Router, TypeScript strict, Tailwind. One app serves the store and `/admin`.
- Photos: direct browser upload to Cloudflare R2 with presigned URLs; the worker makes variants.
- Third parties (Razorpay, Shiprocket, MSG91, email, R2) sit behind interfaces with fakes for tests and local dev.

## Rules
- Work one milestone at a time (M1, M2, ...). Do not change a table name, API path or locked decision without saying so.
- Every endpoint gets an integration test; every admin write goes to the audit log.
- Warnings are errors. `dotnet format`, ESLint and the web type check must pass.
- Never commit secrets. New configuration goes into `.env.example`.
- Commit small, with messages like `M1: add product tables`.
