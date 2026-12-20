import { NextRequest } from "next/server";

export const dynamic = "force-dynamic";

const forwarded = ["authorization", "content-type", "accept", "x-correlation-id"];

async function proxy(request: NextRequest, path: string[]) {
  if (path.some((part) => part === ".." || part.includes("\\") || part.includes(":")))
    return new Response("Bad path.", { status: 400 });
  if (!process.env.API_BASE_URL) return new Response("API_BASE_URL is not set on the website.", { status: 503 });
  const base = process.env.API_BASE_URL.replace(/\/$/, "");
  const url = new URL(`${base}/${path.join("/")}`);
  url.search = request.nextUrl.search;
  const headers = new Headers();
  for (const name of forwarded) {
    const value = request.headers.get(name);
    if (value) headers.set(name, value);
  }
  const hasBody = request.method !== "GET" && request.method !== "HEAD";
  const response = await fetch(url, {
    method: request.method,
    headers,
    body: hasBody ? await request.arrayBuffer() : undefined,
    redirect: "manual"
  });
  const out = new Headers();
  const type = response.headers.get("content-type");
  if (type) out.set("content-type", type);
  const correlation = response.headers.get("x-correlation-id");
  if (correlation) out.set("x-correlation-id", correlation);
  // A change stream must reach the browser as it arrives. Buffering it would hold the page until the stream ends.
  if (type?.includes("text/event-stream"))
    return new Response(response.body, { status: response.status, headers: out });
  return new Response(response.status === 204 ? null : await response.arrayBuffer(), {
    status: response.status,
    headers: out
  });
}

type Context = { params: Promise<{ path: string[] }> };

export async function GET(request: NextRequest, context: Context) {
  return proxy(request, (await context.params).path);
}

export async function POST(request: NextRequest, context: Context) {
  return proxy(request, (await context.params).path);
}

export async function PUT(request: NextRequest, context: Context) {
  return proxy(request, (await context.params).path);
}

export async function DELETE(request: NextRequest, context: Context) {
  return proxy(request, (await context.params).path);
}
