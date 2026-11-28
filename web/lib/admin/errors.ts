import { ApiError } from "@/lib/api";

/** The first thing the API said was wrong (a field message, or the problem title), or the fallback for network errors. */
export function firstProblem(error: unknown, fallback: string): string {
  if (error instanceof ApiError) {
    const errors = error.problem.errors;
    return (errors && Object.values(errors)[0]?.[0]) || error.message;
  }

  return fallback;
}

/** Field messages from a VALIDATION_FAILED problem ({} for anything else). */
export function fieldErrors(error: unknown): Record<string, string[]> {
  return error instanceof ApiError && error.problem.errors ? error.problem.errors : {};
}
