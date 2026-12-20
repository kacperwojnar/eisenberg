export type Role = "admin" | "user";
export type AuthConfig = { tenantId: string; clientId: string };
export type Me = { id: string; email: string; role: Role; organizationIds: string[] };

const tokenKey = "eisenberg-token";

let authConfig: Promise<AuthConfig> | null = null;

/** The Entra External ID tenant and app registration the API accepts. Asked once per page load. */
export function authConfiguration(): Promise<AuthConfig> {
  authConfig ??= fetch("/backend/auth").then(async (response) => {
    if (!response.ok) throw new Error("The website cannot reach the API.");
    return (await response.json()) as AuthConfig;
  });
  return authConfig;
}

function decodeExpiry(token: string): number | null {
  try {
    const payload = JSON.parse(atob(token.split(".")[1].replaceAll("-", "+").replaceAll("_", "/")));
    return typeof payload.exp === "number" ? payload.exp : null;
  } catch {
    return null;
  }
}

/** The Entra token, or an empty string when there is none or it has expired. */
export function signInToken(): string {
  if (typeof window === "undefined") return "";
  const token = sessionStorage.getItem(tokenKey) || "";
  if (!token) return "";
  const expiry = decodeExpiry(token);
  if (expiry !== null && expiry * 1000 < Date.now() + 30_000) {
    sessionStorage.removeItem(tokenKey);
    return "";
  }
  return token;
}

export function storeSignInToken(token: string) {
  sessionStorage.setItem(tokenKey, token);
}

export async function signOut() {
  const config = await authConfiguration();
  sessionStorage.removeItem(tokenKey);
  const url = new URL(`https://${config.tenantId}.ciamlogin.com/${config.tenantId}/oauth2/v2.0/logout`);
  url.searchParams.set("post_logout_redirect_uri", window.location.origin + "/login");
  window.location.href = url.toString();
}

function apiUrl(path: string) {
  return `/backend${path}`;
}

function headers(): Record<string, string> {
  const token = signInToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
}

/** The sign-in token ran out: start the sign-in again instead of showing errors. */
async function handleUnauthorized(response: Response) {
  if (response.status !== 401 || typeof window === "undefined") return;
  if (window.location.pathname !== "/login") {
    sessionStorage.removeItem(tokenKey);
    window.location.href = "/login";
  }
}

export async function apiBlobUrl(path: string): Promise<string> {
  const response = await fetch(apiUrl(path), { headers: headers() });
  if (!response.ok) {
    await handleUnauthorized(response);
    throw new Error(await response.text());
  }
  return URL.createObjectURL(await response.blob());
}

export type FieldProblem = { property: string | null; message: string };

export class ApiError extends Error {
  problems: FieldProblem[];
  status: number;

  constructor(message: string, problems: FieldProblem[] = [], status = 0) {
    super(message);
    this.problems = problems;
    this.status = status;
  }
}

function describe(status: number, text: string): string {
  const trimmed = text.trim();
  if (trimmed) {
    try {
      const body = JSON.parse(trimmed) as { title?: string; detail?: string; message?: string };
      if (body.detail || body.title || body.message) return body.detail || body.message || body.title || trimmed;
    } catch {
      // Plain text.
    }
    return trimmed.startsWith('"') && trimmed.endsWith('"') ? trimmed.slice(1, -1) : trimmed;
  }
  if (status === 403) return "This account may not do that.";
  if (status === 404) return "It no longer exists. Reload the page.";
  if (status === 413) return "The file is too large.";
  if (status >= 500) return "The server could not answer. Try again in a moment.";
  return `The request failed (${status}).`;
}

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const next = new Headers(init.headers);
  for (const [key, value] of Object.entries(headers())) next.set(key, value);
  if (init.body && !(init.body instanceof FormData) && !next.has("Content-Type"))
    next.set("Content-Type", "application/json");
  let response: Response;
  try {
    response = await fetch(apiUrl(path), { ...init, headers: next });
  } catch {
    throw new ApiError("The website cannot reach the API.");
  }
  if (!response.ok) {
    await handleUnauthorized(response);
    const text = await response.text();
    try {
      const body = JSON.parse(text) as { problems?: FieldProblem[] };
      if (Array.isArray(body.problems))
        throw new ApiError(body.problems.map((problem) => problem.message).join(" "), body.problems, response.status);
    } catch (error) {
      if (error instanceof ApiError) throw error;
    }
    throw new ApiError(describe(response.status, text), [], response.status);
  }
  if (response.status === 204) return undefined as T;
  const type = response.headers.get("content-type") || "";
  if (!type.includes("json")) return undefined as T;
  return (await response.json()) as T;
}

/** Archives a form: the worker stops its queued runs. */
export function archiveForm(id: string): Promise<unknown> {
  return api(`/admin/forms/${id}/archive`, { method: "POST" });
}

/** Runs an action and turns its error into a sentence for the page. */
export async function attempt(work: () => Promise<unknown>, onError: (message: string) => void): Promise<boolean> {
  try {
    await work();
    return true;
  } catch (error) {
    onError((error as Error).message || "Something went wrong.");
    return false;
  }
}
