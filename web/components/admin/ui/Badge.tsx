type Tone = "neutral" | "good" | "warn" | "bad" | "info";

const tones: Record<Tone, string> = {
  neutral: "border-line text-muted",
  good: "border-green-700 text-green-800",
  warn: "border-amber-600 text-amber-800",
  bad: "border-sale text-sale",
  info: "border-blue-700 text-blue-800",
};

/** Status words the admin shows, and how each looks. Unknown statuses are neutral. */
const statusTones: Record<string, Tone> = {
  active: "good",
  ready: "good",
  done: "good",
  published: "good",
  draft: "neutral",
  archived: "neutral",
  queued: "info",
  uploading: "info",
  processing: "info",
  running: "info",
  low: "warn",
  scheduled: "warn",
  paused: "warn",
  expired: "neutral",
  used_up: "neutral",
  unpublished: "warn",
  failed: "bad",
  out: "bad",
};

export function Badge({ tone = "neutral", children }: { tone?: Tone; children: React.ReactNode }) {
  return <span className={`inline-flex items-center rounded-full border px-2 py-0.5 text-xs font-semibold ${tones[tone]}`}>{children}</span>;
}

/** A status such as "draft", "active" or "failed", coloured by meaning. */
export function StatusBadge({ status, label }: { status: string; label?: string }) {
  return <Badge tone={statusTones[status] ?? "neutral"}>{label ?? status.charAt(0).toUpperCase() + status.slice(1)}</Badge>;
}
