"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";
import type { MonthlyCharge } from "@/lib/products";

type State = { error?: string; ok?: string; preview?: MonthlyCharge } | null;

function message(error: unknown) {
  if (error instanceof Error && error.message === "API 403") return "Você não tem permissão para esta operação.";
  if (error instanceof Error && error.message === "API 409") return "A operação conflita com a vigência ou com um registro existente.";
  return "Não foi possível concluir a operação. Confira os dados e tente novamente.";
}

export async function createSubscription(customerId: string, _state: State, data: FormData): Promise<State> {
  const price = String(data.get("price") ?? "").replace(",", ".");
  if (!/^\d+(\.\d{1,2})?$/.test(price) || Number(price) <= 0 || !Number.isSafeInteger(Math.round(Number(price) * 100))) return { error: "Informe um preço positivo com até duas casas decimais." };
  const firstDueDate = String(data.get("firstDueDate") ?? "");
  try {
    await api(`/customers/${customerId}/subscriptions`, { method: "POST", body: JSON.stringify({ productId: data.get("productId"), priceCents: Math.round(Number(price) * 100), startDate: data.get("startDate"), firstDueDate, referenceDay: Number(firstDueDate.slice(-2)) }) });
  } catch (error) { return { error: message(error) }; }
  revalidatePath("/customers");
  return { ok: "Produto vinculado." };
}

export async function endSubscription(id: string, _state: State, data: FormData): Promise<State> {
  try { await api(`/subscriptions/${id}/end`, { method: "POST", body: JSON.stringify({ effectiveDate: data.get("effectiveDate") }) }); }
  catch (error) { return { error: message(error) }; }
  revalidatePath("/customers");
  return { ok: "Vínculo encerrado." };
}

export async function monthlyCharge(id: string, confirm: boolean, _state: State, data: FormData): Promise<State> {
  const competence = String(data.get("competence") ?? "");
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(competence)) return { error: "Informe uma competência válida." };
  try {
    const preview = await api<MonthlyCharge>(`/subscriptions/${id}/monthly-charges${confirm ? "" : "/preview"}`, { method: "POST", body: JSON.stringify({ competence }) });
    if (confirm) { revalidatePath("/charges"); revalidatePath("/customers"); }
    return { preview, ok: confirm ? "Cobrança disponível." : undefined };
  } catch (error) { return { error: message(error) }; }
}
