import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  cacheComponents: true,
  partialPrefetching: true,
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
  // The browser always calls the API on the same origin (/api/...), so the sign-in cookies are first-party and the
  // admin cookie can be SameSite=Strict. In production Caddy sends /api/* straight to the API and this rewrite is never
  // reached; in local development Next.js forwards /api/* to API_INTERNAL_URL (read when `next dev` or `next build` starts).
  async rewrites() {
    const api = (process.env.API_INTERNAL_URL ?? "http://localhost:5080").replace(/\/$/, "");
    return [
      { source: "/api/:path*", destination: `${api}/api/:path*` },
      // Processed photos: the API serves them from the local store in development; production uses the R2 media domain.
      { source: "/media/:path*", destination: `${api}/media/:path*` },
    ];
  },
};

export default nextConfig;
