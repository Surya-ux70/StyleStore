import { act, fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ConfirmProvider, useConfirm } from "./ConfirmDialog";
import { DataTable, type Column } from "./DataTable";
import { checkFiles, Dropzone } from "./Dropzone";
import { StatusBadge } from "./Badge";
import { TextInput } from "./Form";
import { TOAST_MS, ToastProvider, useToast } from "./Toasts";

type Row = { id: string; title: string };
const columns: Column<Row>[] = [{ key: "title", header: "Title", render: (r) => r.title, sortable: true }];

describe("DataTable", () => {
  it("shows loading, empty and error states", () => {
    const { rerender } = render(<DataTable caption="Products" columns={columns} rows={null} rowKey={(r) => r.id} />);
    expect(screen.getByRole("status")).toHaveTextContent("Loading");

    rerender(<DataTable caption="Products" columns={columns} rows={[]} rowKey={(r) => r.id} empty={<p>No products yet</p>} />);
    expect(screen.getByText("No products yet")).toBeInTheDocument();

    const retry = vi.fn();
    rerender(<DataTable caption="Products" columns={columns} rows={[]} rowKey={(r) => r.id} error="Could not load" onRetry={retry} />);
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(retry).toHaveBeenCalled();
  });

  it("selects rows for bulk actions, sorts by the server and loads more", async () => {
    const onSort = vi.fn();
    const onMore = vi.fn();
    function Harness() {
      const [selected, setSelected] = useState<Set<string>>(new Set());
      return (
        <>
          <DataTable
            caption="Products"
            columns={columns}
            rows={[{ id: "a", title: "Oxford" }, { id: "b", title: "Linen" }]}
            rowKey={(r) => r.id}
            selected={selected}
            onSelectedChange={setSelected}
            sort={{ key: "title", dir: "asc" }}
            onSortChange={onSort}
            hasMore
            onLoadMore={onMore}
          />
          <output>{[...selected].join(",")}</output>
        </>
      );
    }

    render(<Harness />);
    expect(screen.getByRole("table", { name: "Products" })).toBeInTheDocument();
    await userEvent.click(screen.getByLabelText("Select row b"));
    expect(document.querySelector("output")).toHaveTextContent("b");
    await userEvent.click(screen.getByLabelText("Select all rows"));
    expect(document.querySelector("output")).toHaveTextContent("a,b");

    expect(screen.getByRole("columnheader", { name: /Title/ })).toHaveAttribute("aria-sort", "ascending");
    await userEvent.click(screen.getByRole("button", { name: /Title/ }));
    expect(onSort).toHaveBeenCalledWith({ key: "title", dir: "desc" });
    await userEvent.click(screen.getByRole("button", { name: "Load more" }));
    expect(onMore).toHaveBeenCalled();
  });
});

describe("ConfirmDialog", () => {
  function Asker({ onAnswer }: { onAnswer: (ok: boolean) => void }) {
    const confirm = useConfirm();
    return (
      <button type="button" onClick={async () => onAnswer(await confirm({ title: "Delete photo?", message: "This cannot be undone.", confirmLabel: "Delete", danger: true }))}>
        Delete
      </button>
    );
  }

  it("answers yes on confirm and no on cancel or Escape, focusing Cancel first", async () => {
    const answers: boolean[] = [];
    render(
      <ConfirmProvider>
        <Asker onAnswer={(ok) => answers.push(ok)} />
      </ConfirmProvider>,
    );

    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    const dialog = screen.getByRole("alertdialog", { name: "Delete photo?" });
    expect(dialog).toHaveAccessibleDescription("This cannot be undone.");
    expect(screen.getByRole("button", { name: "Cancel" })).toHaveFocus();
    await userEvent.click(screen.getAllByRole("button", { name: "Delete" })[1]);

    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    await userEvent.click(screen.getByRole("button", { name: "Cancel" }));

    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    await userEvent.keyboard("{Escape}");

    expect(answers).toEqual([true, false, false]);
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();
  });
});

describe("Toasts", () => {
  afterEach(() => vi.useRealTimers());

  it("announces messages and removes them after a while", () => {
    vi.useFakeTimers();
    function Saver() {
      const toast = useToast();
      return (
        <>
          <button type="button" onClick={() => toast.info("Saved")}>
            Save
          </button>
          <button type="button" onClick={() => toast.error("Could not save")}>
            Fail
          </button>
        </>
      );
    }

    render(
      <ToastProvider>
        <Saver />
      </ToastProvider>,
    );
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    fireEvent.click(screen.getByRole("button", { name: "Fail" }));
    expect(screen.getByRole("status")).toHaveTextContent("Saved");
    expect(screen.getByRole("alert")).toHaveTextContent("Could not save");

    act(() => vi.advanceTimersByTime(TOAST_MS.info));
    expect(screen.queryByText("Saved")).not.toBeInTheDocument();
    expect(screen.getByText("Could not save")).toBeInTheDocument();
    act(() => vi.advanceTimersByTime(TOAST_MS.error));
    expect(screen.queryByText("Could not save")).not.toBeInTheDocument();
  });
});

describe("Dropzone", () => {
  const photo = (name: string, type: string, size: number) => new File([new Uint8Array(size)], name, { type });
  const accept = ["image/jpeg", "image/png", "image/webp"];

  it("keeps photos of the right type and size and explains the rest", () => {
    const { accepted, rejected } = checkFiles([photo("a.jpg", "image/jpeg", 10), photo("b.gif", "image/gif", 10), photo("c.png", "image/png", 3 * 1024 * 1024)], accept, 2 * 1024 * 1024);
    expect(accepted.map((f) => f.name)).toEqual(["a.jpg"]);
    expect(rejected).toEqual(["b.gif is not a JPEG, PNG or WebP photo.", "c.png is larger than 2 MB."]);
  });

  it("takes dropped and picked files", async () => {
    const onFiles = vi.fn();
    const onReject = vi.fn();
    render(<Dropzone label="Add photos" accept={accept} maxBytes={1024} onFiles={onFiles} onReject={onReject} />);

    fireEvent.drop(screen.getByText("Add photos").closest("label")!, { dataTransfer: { files: [photo("a.webp", "image/webp", 10), photo("b.txt", "text/plain", 1)] } });
    expect(onFiles).toHaveBeenCalledWith([expect.objectContaining({ name: "a.webp" })]);
    expect(onReject).toHaveBeenCalledWith(["b.txt is not a JPEG, PNG or WebP photo."]);

    await userEvent.upload(screen.getByLabelText(/Add photos/), photo("c.jpg", "image/jpeg", 10));
    expect(onFiles).toHaveBeenLastCalledWith([expect.objectContaining({ name: "c.jpg" })]);
  });
});

describe("Form and badges", () => {
  it("links a field to its label and error", () => {
    render(<TextInput label="Title" error="A title of 1 to 200 characters." defaultValue="" />);
    const input = screen.getByLabelText("Title");
    expect(input).toHaveAttribute("aria-invalid", "true");
    expect(input).toHaveAccessibleDescription("A title of 1 to 200 characters.");
  });

  it("words statuses for people", () => {
    render(<StatusBadge status="draft" />);
    expect(screen.getByText("Draft")).toBeInTheDocument();
  });
});
