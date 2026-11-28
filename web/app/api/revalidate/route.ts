import { revalidateTag } from "next/cache";
import { NextResponse } from "next/server";
import { parseTags, verifyRevalidation } from "@/lib/revalidate";

/**
 * Called by the .NET worker's RevalidatePages job (LLD section 16) when products, collections or pages change. In
 * production Caddy sends /api/* to the .NET API, so the worker calls this on the internal network (http://web:3000).
 */
export async function POST(request: Request) {
  const secret = process.env.REVALIDATE_SECRET;
  if (!secret) {
    return NextResponse.json({ error: "Revalidation is not configured." }, { status: 503 });
  }

  const body = await request.text();
  const valid = verifyRevalidation(
    secret,
    request.headers.get("x-revalidate-timestamp"),
    body,
    request.headers.get("x-revalidate-signature"),
    Math.floor(Date.now() / 1000),
  );
  if (!valid) {
    return NextResponse.json({ error: "Invalid or expired signature." }, { status: 401 });
  }

  const tags = parseTags(body);
  for (const tag of tags) {
    // "max": serve the old page while the new one is built (Next.js 16 recommendation).
    revalidateTag(tag, "max");
  }

  return NextResponse.json({ revalidated: tags });
}
