import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { describe, expect, it } from "vitest";

/**
 * A server file that imports a constant or helper from a "use client" module gets a client reference (a function that
 * throws), not the value; M4 shipped `limit=function…` to the API that way. Server files may import only components
 * (PascalCase) and types from client modules.
 */

const root = resolve(__dirname, "..");

function files(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return name === "node_modules" || name.startsWith(".") ? [] : files(path);
    return /\.(ts|tsx)$/.test(name) && !/\.test\.(ts|tsx)$/.test(name) ? [path] : [];
  });
}

const isClient = (path: string) => /^\s*["']use client["']/.test(readFileSync(path, "utf8"));

function resolveImport(from: string, spec: string): string | null {
  const base = spec.startsWith("@/") ? join(root, spec.slice(2)) : spec.startsWith(".") ? resolve(dirname(from), spec) : null;
  if (!base) return null;
  for (const candidate of [base, `${base}.ts`, `${base}.tsx`, join(base, "index.ts"), join(base, "index.tsx")]) {
    if (existsSync(candidate) && statSync(candidate).isFile()) return candidate;
  }

  return null;
}

describe("server and client boundary", () => {
  it("server files import only components and types from client modules", () => {
    const problems: string[] = [];
    const all = [...files(join(root, "app")), ...files(join(root, "components")), ...files(join(root, "lib"))];
    for (const file of all.filter((f) => !isClient(f))) {
      const source = readFileSync(file, "utf8");
      for (const match of source.matchAll(/import\s+(type\s+)?\{([^}]+)\}\s+from\s+["']([^"']+)["']/g)) {
        if (match[1]) continue; // import type { ... }
        const target = resolveImport(file, match[3]);
        if (!target || !isClient(target)) continue;
        const names = match[2]
          .split(",")
          .map((n) => n.trim())
          .filter((n) => n && !n.startsWith("type "))
          .map((n) => n.split(/\s+as\s+/)[0]);
        for (const name of names.filter((n) => !/^[A-Z][a-z]/.test(n))) {
          problems.push(`${file.replace(root, "")} imports ${name} from client module ${match[3]}`);
        }
      }
    }

    expect(problems).toEqual([]);
  });
});
