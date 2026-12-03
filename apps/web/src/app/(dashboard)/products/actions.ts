"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export async function saveProduct(id: string | null, _state: { error?: string; ok?: string } | null, data: FormData) {
  const value = String(data.get("price") ?? "").replace(",", ".");
  if (!/^\d+(\.\d{1,2})?$/.test(value) || Number(value) <= 0 || !Number.isSafeInteger(Math.round(Number(value) * 100))) return { error: "Informe um preço positivo com até duas casas decimais." };
  try {
    await api(id ? `/products/${id}` : "/products", { method: id ? "PUT" : "POST", body: JSON.stringify({ name: String(data.get("name") ?? "").trim(), description: String(data.get("description") ?? "").trim() || null, defaultPriceCents: Math.round(Number(value) * 100), active: data.get("active") === "on", periodicity: "monthly" }) });
  } catch (error) {
    if (error instanceof Error && error.message === "API 403") return { error: "Você não tem permissão para alterar produtos." };
    return { error: "Não foi possível salvar o produto. Confira os dados e tente novamente." };
  }
  revalidatePath("/products");
  revalidatePath("/customers");
  return { ok: "Produto salvo." };
}
