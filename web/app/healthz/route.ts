// Liveness of the website container. It does not call the API, so a slow API does not restart the website.
export const dynamic = "force-dynamic";

export function GET() {
  return Response.json({ status: "ok" });
}
