"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export async function savePortfolio(id: string | null, _state: { error?: string; ok?: string } | null, data: FormData) {
  try {
    await api(id ? `/portfolios/${id}` : "/portfolios", {
      method: id ? "PUT" : "POST",
      body: JSON.stringify({ name: String(data.get("name") ?? "").trim(), description: String(data.get("description") ?? "").trim() || null, responsibleUserId: String(data.get("responsibleUserId") ?? ""), active: data.get("active") === "on" }),
    });
  } catch (error) {
    if (error instanceof Error && error.message === "API 409") return { error: "Já existe uma carteira com este nome." };
    if (error instanceof Error && error.message === "API 403") return { error: "Você não tem permissão para alterar carteiras." };
    return { error: "Não foi possível salvar a carteira. Confira os dados e tente novamente." };
  }
  revalidatePath("/portfolios");
  revalidatePath("/customers");
  return { ok: "Carteira salva." };
}
