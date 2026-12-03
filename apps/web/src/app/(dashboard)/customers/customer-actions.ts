"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export type CustomerState = { error?: string; ok?: string } | null;

export async function saveCustomer(id: string | null, _previous: CustomerState, data: FormData): Promise<CustomerState> {
  try {
    await api(id ? `/customers/${id}` : "/customers", {
      method: id ? "PUT" : "POST",
      body: JSON.stringify({ name: String(data.get("name") ?? "").trim(), document: String(data.get("document") ?? "").trim() || null }),
    });
  } catch (error) {
    if (error instanceof Error && error.message === "API 409") return { error: "Este documento já está cadastrado para outro cliente." };
    if (error instanceof Error && error.message === "API 403") return { error: "Você não tem permissão para alterar clientes." };
    return { error: "Não foi possível salvar o cliente. Confira os dados e tente novamente." };
  }
  revalidatePath("/customers");
  revalidatePath("/charges");
  return { ok: id ? "Cliente atualizado." : "Cliente cadastrado." };
}
