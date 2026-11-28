"use client";

import { useId, useState, type DragEvent } from "react";

type Props = {
  label: string;
  /** Allowed MIME types, e.g. ["image/jpeg", "image/png", "image/webp"]. */
  accept: string[];
  maxBytes: number;
  multiple?: boolean;
  disabled?: boolean;
  onFiles: (files: File[]) => void;
  /** Why some files were left out ("big.jpg is larger than 25 MB"). */
  onReject?: (messages: string[]) => void;
};

/** Splits files into the ones to upload and messages about the ones that cannot be. */
export function checkFiles(files: File[], accept: string[], maxBytes: number): { accepted: File[]; rejected: string[] } {
  const accepted: File[] = [];
  const rejected: string[] = [];
  for (const file of files) {
    if (!accept.includes(file.type)) {
      rejected.push(`${file.name} is not a JPEG, PNG or WebP photo.`);
    } else if (file.size > maxBytes) {
      rejected.push(`${file.name} is larger than ${Math.round(maxBytes / (1024 * 1024))} MB.`);
    } else {
      accepted.push(file);
    }
  }

  return { accepted, rejected };
}

/** Drop photos here or pick them; keyboard users get a normal file input behind the label. */
export function Dropzone({ label, accept, maxBytes, multiple = true, disabled, onFiles, onReject }: Props) {
  const id = useId();
  const [over, setOver] = useState(false);

  const take = (list: FileList | null) => {
    const { accepted, rejected } = checkFiles(Array.from(list ?? []), accept, maxBytes);
    if (rejected.length > 0) {
      onReject?.(rejected);
    }

    if (accepted.length > 0) {
      onFiles(multiple ? accepted : accepted.slice(0, 1));
    }
  };

  const onDrop = (event: DragEvent<HTMLLabelElement>) => {
    event.preventDefault();
    setOver(false);
    if (!disabled) {
      take(event.dataTransfer.files);
    }
  };

  return (
    <label
      htmlFor={id}
      onDragOver={(event) => {
        event.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={onDrop}
      data-over={over || undefined}
      className={`flex cursor-pointer flex-col items-center justify-center gap-1 rounded-lg border-2 border-dashed px-6 py-8 text-center text-sm focus-within:outline focus-within:outline-2 ${
        over ? "border-foreground bg-neutral-50" : "border-line"
      } ${disabled ? "cursor-not-allowed opacity-50" : ""}`}
    >
      <span className="font-semibold">{label}</span>
      <span className="text-muted">Drag photos here, or click to choose. JPEG, PNG or WebP, at least 1,200 px wide.</span>
      <input
        id={id}
        type="file"
        className="sr-only"
        accept={accept.join(",")}
        multiple={multiple}
        disabled={disabled}
        onChange={(event) => {
          take(event.target.files);
          event.target.value = ""; // the same file can be picked again
        }}
      />
    </label>
  );
}
