"use client";

import { useEffect, useState } from "react";
import { addressLine, createAddress, deleteAddress, fetchAddresses, updateAddress, type Address } from "@/lib/store/addresses";
import { useCustomer } from "../store/CustomerProvider";
import { LoginToContinue } from "../store/LoginToContinue";
import { Button } from "../ui/Button";
import { Skeleton } from "../ui/Skeleton";
import { useToast } from "../ui/Toast";
import { AddressForm } from "./AddressForm";

/** Saved addresses (LLD: /account/addresses, browser-rendered): add, edit, delete and choose the default. */
export function AddressesPage() {
  return (
    <div className="mx-auto max-w-2xl px-4 py-6 md:px-6">
      <h1 className="mb-6 font-display text-[1.75rem] font-bold uppercase">Addresses</h1>
      <LoginToContinue reason="to see your addresses">
        <AddressBook />
      </LoginToContinue>
    </div>
  );
}

function AddressBook() {
  const { customer } = useCustomer();
  const toast = useToast();
  const [addresses, setAddresses] = useState<Address[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [editing, setEditing] = useState<Address | "new" | null>(null);

  useEffect(() => {
    let active = true;
    fetchAddresses().then(
      (items) => active && setAddresses(items),
      () => active && setFailed(true),
    );
    return () => {
      active = false;
    };
  }, [customer?.id]);

  if (failed) return <p>Your addresses could not be loaded. Please try again.</p>;
  if (!addresses) return <Skeleton className="h-32 w-full" />;

  const reload = async () => setAddresses(await fetchAddresses());

  if (editing) {
    return (
      <section aria-labelledby="address-form-title">
        <h2 id="address-form-title" className="mb-4 font-semibold">
          {editing === "new" ? "New address" : "Edit address"}
        </h2>
        <AddressForm
          initial={editing === "new" ? null : editing}
          showDefault={addresses.length > 0 && !(editing !== "new" && editing.isDefault)}
          onCancel={() => setEditing(null)}
          onSave={async (input) => {
            if (editing === "new") await createAddress(input);
            else await updateAddress(editing.id, input);
            await reload();
            setEditing(null);
            toast.show("Address saved");
          }}
        />
      </section>
    );
  }

  return (
    <div className="flex flex-col gap-4">
      {addresses.length === 0 ? (
        <p>No saved addresses yet. Add one now and checkout gets quicker.</p>
      ) : (
        <ul className="flex flex-col gap-3">
          {addresses.map((a) => (
            <li key={a.id} className="border border-grey-200 p-4">
              <p className="font-semibold">
                {a.name}
                {a.isDefault && <span className="ml-2 border border-ink px-1.5 py-0.5 text-xs uppercase">Default</span>}
              </p>
              <p className="mt-1 text-sm">{addressLine(a)}</p>
              <p className="mt-1 text-sm text-grey-500">Mobile {a.phone}</p>
              <div className="mt-3 flex flex-wrap gap-4 text-sm">
                <button type="button" className="underline" onClick={() => setEditing(a)} aria-label={`Edit address for ${a.name}`}>
                  Edit
                </button>
                {!a.isDefault && (
                  <button
                    type="button"
                    className="underline"
                    onClick={async () => {
                      await updateAddress(a.id, { ...a, line2: a.line2 ?? "", landmark: a.landmark ?? "", isDefault: true });
                      await reload();
                    }}
                  >
                    Make default
                  </button>
                )}
                <button
                  type="button"
                  className="text-sale underline"
                  onClick={async () => {
                    await deleteAddress(a.id);
                    await reload();
                    toast.show("Address deleted");
                  }}
                  aria-label={`Delete address for ${a.name}`}
                >
                  Delete
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
      <div>
        <Button variant="secondary" onClick={() => setEditing("new")}>
          Add an address
        </Button>
      </div>
    </div>
  );
}
