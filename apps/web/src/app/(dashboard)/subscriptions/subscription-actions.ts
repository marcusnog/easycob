"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export type SubscriptionState = { error?: string; ok?: string } | null;

function revalidate() {
  revalidatePath("/subscriptions");
  revalidatePath("/customers");
}

export async function createSubscription(customerId: string, _previous: SubscriptionState, formData: FormData): Promise<SubscriptionState> {
  const productId = String(formData.get("productId") ?? "");
  const amountText = String(formData.get("amount") ?? "").trim().replace(",", ".");
  const amount = Number(amountText);
  const dayOfMonth = Number(formData.get("dayOfMonth"));
  const startDate = String(formData.get("startDate") ?? "");
  const endDate = String(formData.get("endDate") ?? "");
  if (!productId) return { error: "Escolha um produto." };
  if (!amountText || !Number.isFinite(amount) || amount < 0.01) return { error: "Informe um valor de pelo menos 0,01." };
  if (!Number.isInteger(dayOfMonth) || dayOfMonth < 1 || dayOfMonth > 31) return { error: "O dia do vencimento deve estar entre 1 e 31." };
  if (!startDate) return { error: "Informe a data de início." };
  try {
    await api("/subscriptions", {
      method: "POST",
      body: JSON.stringify({ customerId, productId, amount, dayOfMonth, startDate, endDate: endDate || null }),
    });
  } catch (error) {
    const message = error instanceof Error ? error.message : "";
    if (message === "API 403") return { error: "Você não tem permissão para criar assinaturas." };
    if (message === "API 400") return { error: "Confira os dados: o início deve ser hoje ou depois e cair no dia do vencimento; o término não pode ser anterior ao início." };
    return { error: "Não foi possível criar a assinatura." };
  }
  revalidate();
  return { ok: "Assinatura criada." };
}

async function transition(id: string, action: "pause" | "resume" | "cancel", done: string): Promise<SubscriptionState> {
  try {
    await api(`/subscriptions/${id}/${action}`, { method: "POST" });
  } catch (error) {
    const message = error instanceof Error ? error.message : "";
    if (message === "API 403") return { error: "Você não tem permissão para alterar assinaturas." };
    if (message === "API 404") return { error: "Assinatura não encontrada. Atualize a página." };
    if (message === "API 409") return { error: "A situação da assinatura mudou. Atualize a página e tente novamente." };
    return { error: "Não foi possível alterar a assinatura." };
  }
  revalidate();
  return { ok: done };
}

export async function pauseSubscription(id: string, _previous: SubscriptionState): Promise<SubscriptionState> {
  void _previous;
  return transition(id, "pause", "Assinatura pausada.");
}
export async function resumeSubscription(id: string, _previous: SubscriptionState): Promise<SubscriptionState> {
  void _previous;
  return transition(id, "resume", "Assinatura retomada.");
}
export async function cancelSubscription(id: string, _previous: SubscriptionState): Promise<SubscriptionState> {
  void _previous;
  return transition(id, "cancel", "Assinatura cancelada.");
}
