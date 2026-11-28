/**
 * Photo upload (build plan 7.3, LLD section 14): ask the API for presigned URLs (up to 20 files per request), PUT each file
 * straight to storage with XMLHttpRequest so progress can be shown, three at a time, then tell the API they arrived. The
 * worker then makes the sizes; poll GET /admin/media?ids= until each is ready or failed.
 */

import { api, ApiError } from "@/lib/api";
import type { MediaState } from "./types";

export const ACCEPTED_TYPES = ["image/jpeg", "image/png", "image/webp"];
export const MAX_BYTES = 25 * 1024 * 1024;
export const PARALLEL_UPLOADS = 3;
const PRESIGN_BATCH = 20;

type Presigned = { mediaId: string; uploadUrl: string; headers: Record<string, string>; expiresAt: string };

export type UploadTarget = { purpose: "product" | "banner" | "look" | "article"; productId?: string; colourId?: string; kind?: string; crop?: "desktop" | "mobile" };

export type UploadProgress = { file: File; mediaId?: string; percent: number; error?: string; done: boolean };

/** Runs the tasks with at most <limit> at once, in order of starting. */
export async function runLimited<T>(tasks: (() => Promise<T>)[], limit: number): Promise<PromiseSettledResult<T>[]> {
  const results: PromiseSettledResult<T>[] = new Array(tasks.length);
  let next = 0;
  const worker = async () => {
    while (next < tasks.length) {
      const index = next++;
      try {
        results[index] = { status: "fulfilled", value: await tasks[index]() };
      } catch (reason) {
        results[index] = { status: "rejected", reason };
      }
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, tasks.length) }, worker));
  return results;
}

/** PUTs one file with progress. Resolves when storage answers 2xx. */
export function putFile(url: string, headers: Record<string, string>, file: File, onProgress: (percent: number) => void): Promise<void> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("PUT", url);
    for (const [name, value] of Object.entries(headers)) {
      xhr.setRequestHeader(name, value);
    }

    xhr.upload.onprogress = (event) => event.lengthComputable && onProgress(Math.round((event.loaded / event.total) * 100));
    xhr.onload = () => (xhr.status >= 200 && xhr.status < 300 ? resolve() : reject(new Error(`Upload failed (${xhr.status}).`)));
    xhr.onerror = () => reject(new Error("Upload failed: check the connection."));
    xhr.send(file);
  });
}

/**
 * Uploads the files to the target and returns the media ids that reached the worker. <paramref name="onProgress"/> gets the
 * whole list's state after every change.
 */
export async function uploadPhotos(files: File[], target: UploadTarget, onProgress: (progress: UploadProgress[]) => void): Promise<string[]> {
  const progress: UploadProgress[] = files.map((file) => ({ file, percent: 0, done: false }));
  const report = () => onProgress(progress.map((p) => ({ ...p })));
  report();

  const uploaded: string[] = [];
  for (let start = 0; start < files.length; start += PRESIGN_BATCH) {
    const batch = progress.slice(start, start + PRESIGN_BATCH);
    let presigned: Presigned[];
    try {
      // The API answers {items: [...]}, one entry per file, in order.
      ({ items: presigned } = await api<{ items: Presigned[] }>("/api/v1/admin/media/presign", {
        method: "POST",
        body: { ...target, files: batch.map((p) => ({ fileName: p.file.name, contentType: p.file.type, sizeBytes: p.file.size })) },
      }));
    } catch (error) {
      const message = error instanceof ApiError ? firstMessage(error) : "Could not start the upload.";
      batch.forEach((p) => Object.assign(p, { error: message, done: true }));
      report();
      continue;
    }

    batch.forEach((p, i) => (p.mediaId = presigned[i].mediaId));
    const results = await runLimited(
      batch.map((p, i) => async () => {
        await putFile(presigned[i].uploadUrl, presigned[i].headers, p.file, (percent) => {
          p.percent = percent;
          report();
        });
        p.percent = 100;
        report();
      }),
      PARALLEL_UPLOADS,
    );

    const arrived = batch.filter((p, i) => {
      const result = results[i];
      if (result.status === "rejected") {
        Object.assign(p, { error: result.reason instanceof Error ? result.reason.message : "Upload failed.", done: true });
      }

      return result.status === "fulfilled";
    });

    if (arrived.length > 0) {
      try {
        await api<{ items: MediaState[] }>("/api/v1/admin/media/complete", { method: "POST", body: { mediaIds: arrived.map((p) => p.mediaId) } });
        arrived.forEach((p) => (p.done = true));
        uploaded.push(...arrived.map((p) => p.mediaId!));
      } catch (error) {
        const message = error instanceof ApiError ? firstMessage(error) : "The upload could not be finished.";
        arrived.forEach((p) => Object.assign(p, { error: message, done: true }));
      }
    }

    report();
  }

  return uploaded;
}

function firstMessage(error: ApiError): string {
  const errors = error.problem.errors;
  return errors ? Object.values(errors)[0]?.[0] ?? error.message : error.message;
}

/**
 * Bulk photo names (build plan 7.3): {productSlug}_{colour}_{n}.jpg, e.g. oxford-shirt_navy_1.jpg. The colour may contain
 * hyphens ("sky-blue"). Null when the name does not follow the pattern.
 */
export function parseBulkName(fileName: string): { slug: string; colour: string; position: number } | null {
  const match = /^([a-z0-9]+(?:-[a-z0-9]+)*)_([a-z0-9]+(?:[-\s][a-z0-9]+)*)_(\d{1,3})\.(jpe?g|png|webp)$/i.exec(fileName.trim());
  return match ? { slug: match[1].toLowerCase(), colour: match[2].toLowerCase().replace(/\s+/g, "-"), position: Number(match[3]) } : null;
}

/** "Sky Blue" → "sky-blue", to compare a colour name with the one in a file name. */
export function colourKey(name: string): string {
  return name
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-|-$/g, "");
}
