"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { fieldErrors, firstProblem } from "@/lib/admin/errors";
import type { AdminCategory } from "@/lib/admin/types";
import { StatusBadge } from "../ui/Badge";
import { Button, TextInput } from "../ui/Form";
import { Modal } from "../ui/Modal";
import { ErrorState, Loading } from "../ui/States";
import { useToast } from "../ui/Toasts";
import type { Choices } from "./BlockFields";
import { NavigationEditor } from "./NavigationEditor";
import { PageEditor } from "./PageEditor";

type PageRow = { key: string; title: string; publishedAt: string | null; updatedAt: string; hasUnpublishedChanges: boolean; blockCount: number };

/** Homepage, campaign and policy pages (build plan 7.5, M4), plus the menu and offer strip. The page and tab are kept in the URL. */
export function HomepagePage() {
  const router = useRouter();
  const pathname = usePathname();
  const params = useSearchParams();
  const tab = params.get("tab") === "navigation" ? "navigation" : "pages";
  const selected = params.get("page") ?? "home";
  const [pages, setPages] = useState<PageRow[] | null>(null);
  const [choices, setChoices] = useState<Choices | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    api<PageRow[]>("/api/v1/admin/pages").then(setPages, (e: unknown) => setError(firstProblem(e, "Pages could not be loaded.")));
  }, [reload]);

  useEffect(() => {
    Promise.all([api<AdminCategory[]>("/api/v1/admin/categories"), api<{ id: string; title: string }[]>("/api/v1/admin/collections")]).then(
      ([categories, collections]) => setChoices({ categories, collections }),
      () => setChoices({ categories: [], collections: [] }),
    );
  }, []);

  const go = (query: Record<string, string>) => router.replace(`${pathname}?${new URLSearchParams(query)}`);

  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">Homepage and pages</h1>
      <div role="tablist" aria-label="Content" className="flex gap-1 border-b border-line">
        {[
          { id: "pages", label: "Pages" },
          { id: "navigation", label: "Menu and offers" },
        ].map((t) => (
          <button key={t.id} type="button" role="tab" aria-selected={tab === t.id} onClick={() => go(t.id === "pages" ? { page: selected } : { tab: t.id })} className={`-mb-px border-b-2 px-4 py-2 text-sm font-semibold ${tab === t.id ? "border-foreground" : "border-transparent text-muted"}`}>
            {t.label}
          </button>
        ))}
      </div>

      {error && <ErrorState message={error} />}
      {(!pages || !choices) && !error && <Loading />}
      {pages && choices && tab === "navigation" && <NavigationEditor choices={choices} />}
      {pages && choices && tab === "pages" && (
        <div className="grid gap-6 lg:grid-cols-[14rem_1fr]">
          <nav aria-label="Pages" className="flex flex-col gap-1">
            {pages.map((p) => (
              <button key={p.key} type="button" aria-current={p.key === selected ? "page" : undefined} onClick={() => go({ page: p.key })} className={`flex flex-col items-start rounded-md px-3 py-2 text-left text-sm ${p.key === selected ? "bg-foreground text-white" : "hover:bg-neutral-100"}`}>
                <span className="font-semibold">{p.title}</span>
                <span className="text-xs opacity-75">
                  {p.key === "home" ? "/" : `/pages/${p.key}`} · {p.publishedAt ? (p.hasUnpublishedChanges ? "changes to publish" : "live") : "not published"}
                </span>
              </button>
            ))}
            <Button onClick={() => setCreating(true)} className="mt-2">
              New page
            </Button>
          </nav>
          <div>
            {pages.some((p) => p.key === selected) ? (
              <PageEditor key={selected} pageKey={selected} choices={choices} onChanged={() => setReload((n) => n + 1)} />
            ) : (
              <StatusBadge status="failed" label="No such page" />
            )}
          </div>
        </div>
      )}
      {creating && (
        <NewPageDialog
          onClose={() => setCreating(false)}
          onCreated={(key) => {
            setCreating(false);
            setReload((n) => n + 1);
            go({ page: key });
          }}
        />
      )}
    </div>
  );
}

function NewPageDialog({ onClose, onCreated }: { onClose: () => void; onCreated: (key: string) => void }) {
  const toast = useToast();
  const [key, setKey] = useState("");
  const [title, setTitle] = useState("");
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  const create = async (event: FormEvent) => {
    event.preventDefault();
    try {
      await api("/api/v1/admin/pages", { method: "POST", body: { key: key.trim(), title: title.trim() } });
      toast.info("Page created.");
      onCreated(key.trim());
    } catch (e) {
      setErrors(fieldErrors(e));
    }
  };

  return (
    <Modal title="New page" onClose={onClose}>
      <form onSubmit={create} className="flex flex-col gap-3">
        <TextInput label="Title" value={title} onChange={(e) => setTitle(e.target.value)} error={errors.title?.[0]} />
        <TextInput label="Address" value={key} onChange={(e) => setKey(e.target.value)} error={errors.key?.[0]} hint="Lower-case words with hyphens, e.g. diwali-sale. The page opens at /pages/ followed by this." />
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary">
            Create
          </Button>
        </div>
      </form>
    </Modal>
  );
}
