/**
 * Small client for the StyleStore API. Calls go to the same origin (/api/...), with cookies. State-changing requests get
 * the X-CSRF-Token header automatically (the token comes from GET /api/v1/auth/csrf and is cached). Errors arrive as RFC
 * 7807 problem details with a stable `code`, and are thrown as ApiError.
 */

export type Problem = {
  status: number;
  code: string;
  title: string;
  errors?: Record<string, string[]>;
  retryAfterSeconds?: number;
  attemptsLeft?: number;
  /** The whole problem body, for endpoint-specific extras (e.g. an import's "report"). */
  body?: Record<string, unknown>;
};

export class ApiError extends Error {
  constructor(public readonly problem: Problem) {
    super(problem.title);
    this.name = "ApiError";
  }

  get code() {
    return this.problem.code;
  }

  get status() {
    return this.problem.status;
  }

  /** The first message for a field, from a VALIDATION_FAILED problem. */
  fieldError(field: string): string | undefined {
    return this.problem.errors?.[field]?.[0];
  }
}

type Method = "GET" | "POST" | "PATCH" | "PUT" | "DELETE";

let csrfToken: string | null = null;

/** Forget the cached CSRF token (tests, or after the server refused it). */
export function resetCsrfToken() {
  csrfToken = null;
}

async function getCsrfToken(): Promise<string> {
  if (csrfToken) {
    return csrfToken;
  }

  const response = await fetch("/api/v1/auth/csrf", { credentials: "include", cache: "no-store" });
  if (!response.ok) {
    throw new ApiError(await readProblem(response));
  }

  const body = (await response.json()) as { token: string };
  csrfToken = body.token;
  return csrfToken;
}

async function readProblem(response: Response): Promise<Problem> {
  try {
    const body = (await response.json()) as Partial<Problem>;
    return {
      status: response.status,
      code: body.code ?? "UNKNOWN",
      title: body.title ?? "Something went wrong",
      errors: body.errors,
      retryAfterSeconds: body.retryAfterSeconds ?? retryAfterHeader(response),
      attemptsLeft: body.attemptsLeft,
      body: body as Record<string, unknown>,
    };
  } catch {
    return { status: response.status, code: "UNKNOWN", title: "Something went wrong", retryAfterSeconds: retryAfterHeader(response) };
  }
}

function retryAfterHeader(response: Response): number | undefined {
  const value = Number(response.headers.get("Retry-After"));
  return Number.isFinite(value) && value > 0 ? value : undefined;
}

/**
 * Calls the API and returns the parsed JSON body (undefined for an empty body). A 403 FORBIDDEN on a state-changing request
 * is retried once with a fresh CSRF token, because the cookie may have been cleared; the request did not run the first time.
 */
export async function api<T = unknown>(
  path: string,
  options: { method?: Method; body?: unknown; raw?: { body: string; contentType: string }; headers?: Record<string, string> } = {},
): Promise<T> {
  const method = options.method ?? "GET";
  const unsafe = method !== "GET";

  for (let attempt = 0; ; attempt++) {
    const headers: Record<string, string> = { Accept: "application/json", ...options.headers };
    if (options.raw) {
      headers["Content-Type"] = options.raw.contentType;
    } else if (options.body !== undefined) {
      headers["Content-Type"] = "application/json";
    }

    if (unsafe) {
      headers["X-CSRF-Token"] = await getCsrfToken();
    }

    const response = await fetch(path, {
      method,
      headers,
      body: options.raw ? options.raw.body : options.body === undefined ? undefined : JSON.stringify(options.body),
      credentials: "include",
      cache: "no-store",
    });

    if (response.ok) {
      const text = await response.text();
      return (text ? JSON.parse(text) : undefined) as T;
    }

    const problem = await readProblem(response);
    if (unsafe && attempt === 0 && response.status === 403 && problem.code === "FORBIDDEN") {
      resetCsrfToken();
      continue;
    }

    throw new ApiError(problem);
  }
}

/** "in 2 minutes", "in 45 seconds": for lockout and wait messages. */
export function waitText(seconds: number | undefined): string {
  if (!seconds || seconds <= 0) {
    return "in a moment";
  }

  if (seconds < 90) {
    return `in ${Math.ceil(seconds)} seconds`;
  }

  return `in ${Math.ceil(seconds / 60)} minutes`;
}
