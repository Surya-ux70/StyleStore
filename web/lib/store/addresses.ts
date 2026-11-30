import { api } from "@/lib/api";

/** A saved delivery address. `phone` is the ten-digit mobile number. */
export type Address = {
  id: string;
  name: string;
  phone: string;
  line1: string;
  line2: string | null;
  landmark: string | null;
  city: string;
  stateCode: string;
  state: string;
  pincode: string;
  isDefault: boolean;
};

export type AddressInput = Omit<Address, "id" | "state" | "isDefault" | "line2" | "landmark"> & { line2: string; landmark: string; isDefault?: boolean };

export const EMPTY_ADDRESS: AddressInput = { name: "", phone: "", line1: "", line2: "", landmark: "", city: "", stateCode: "", pincode: "" };

/** States and union territories by ISO 3166-2:IN code, in name order (same list as the API). */
export const INDIAN_STATES: { code: string; name: string }[] = [
  ["AN", "Andaman and Nicobar Islands"],
  ["AP", "Andhra Pradesh"],
  ["AR", "Arunachal Pradesh"],
  ["AS", "Assam"],
  ["BR", "Bihar"],
  ["CH", "Chandigarh"],
  ["CG", "Chhattisgarh"],
  ["DH", "Dadra and Nagar Haveli and Daman and Diu"],
  ["DL", "Delhi"],
  ["GA", "Goa"],
  ["GJ", "Gujarat"],
  ["HR", "Haryana"],
  ["HP", "Himachal Pradesh"],
  ["JK", "Jammu and Kashmir"],
  ["JH", "Jharkhand"],
  ["KA", "Karnataka"],
  ["KL", "Kerala"],
  ["LA", "Ladakh"],
  ["LD", "Lakshadweep"],
  ["MP", "Madhya Pradesh"],
  ["MH", "Maharashtra"],
  ["MN", "Manipur"],
  ["ML", "Meghalaya"],
  ["MZ", "Mizoram"],
  ["NL", "Nagaland"],
  ["OD", "Odisha"],
  ["PY", "Puducherry"],
  ["PB", "Punjab"],
  ["RJ", "Rajasthan"],
  ["SK", "Sikkim"],
  ["TN", "Tamil Nadu"],
  ["TS", "Telangana"],
  ["TR", "Tripura"],
  ["UP", "Uttar Pradesh"],
  ["UK", "Uttarakhand"],
  ["WB", "West Bengal"],
].map(([code, name]) => ({ code, name }));

/** The same checks the API makes, so mistakes show before sending. Returns field → message. */
export function validateAddress(input: AddressInput): Record<string, string> {
  const errors: Record<string, string> = {};
  const digits = input.phone.replace(/\D/g, "").replace(/^(91|0)(?=\d{10}$)/, "");
  if (input.name.trim().length < 2) errors.name = "Enter the receiver's name.";
  if (!/^[6-9]\d{9}$/.test(digits)) errors.phone = "Enter a 10-digit mobile number.";
  if (input.line1.trim().length < 3) errors.line1 = "Enter the house number and street.";
  if (input.city.trim().length < 2) errors.city = "Enter the town or city.";
  if (!/^[1-9]\d{5}$/.test(input.pincode.trim())) errors.pincode = "Enter a 6-digit pincode.";
  if (!INDIAN_STATES.some((s) => s.code === input.stateCode)) errors.stateCode = "Choose a state.";
  return errors;
}

/** One line for lists and the checkout summary. */
export function addressLine(a: Pick<Address, "line1" | "line2" | "landmark" | "city" | "state" | "pincode">): string {
  return [a.line1, a.line2, a.landmark, `${a.city}, ${a.state} ${a.pincode}`].filter(Boolean).join(", ");
}

export const fetchAddresses = () => api<{ items: Address[] }>("/api/v1/account/addresses").then((r) => r.items);

export const createAddress = (input: AddressInput) => api<Address>("/api/v1/account/addresses", { method: "POST", body: input });

export const updateAddress = (id: string, input: AddressInput) => api<Address>(`/api/v1/account/addresses/${id}`, { method: "PUT", body: input });

export const deleteAddress = (id: string) => api(`/api/v1/account/addresses/${id}`, { method: "DELETE" });
