// Liveness probe for the web container. Named /healthz so it never clashes with the backend's /api/health.
export function GET() {
  return Response.json({ status: "ok", service: "stylestore-web" });
}
