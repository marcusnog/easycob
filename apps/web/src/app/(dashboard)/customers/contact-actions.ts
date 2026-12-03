"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export type ContactState = { error?: string; ok?: string } | null;

export async function createContact(customerId: string, _previous: ContactState, formData: FormData): Promise<ContactState> {
  const phone = String(formData.get("phone") ?? "").trim();
  const email = String(formData.get("email") ?? "").trim();
  if (!phone && !email) return { error: "Informe um telefone ou e-mail." };
  if (phone && !/^(?:\+[1-9]\d{9,14}|\d{10,11})$/.test(phone.replace(/[\s().-]/g, ""))) return { error: "Informe um telefone com DDD ou em formato E.164, como +5511999998888." };
  if (formData.get("whatsAppOptIn") === "on" && !String(formData.get("consentSource") ?? "").trim()) return { error: "Informe a origem do consentimento." };
  try {
    await api(`/customers/${customerId}/contacts`, {
      method: "POST",
      body: JSON.stringify({ phone: phone || null, email: email || null, whatsAppOptIn: formData.get("whatsAppOptIn") === "on", consentSource: String(formData.get("consentSource") ?? "").trim() || null }),
    });
  } catch (error) {
    if (error instanceof Error && error.message === "API 403") return { error: "Você não tem permissão para cadastrar contatos." };
    if (error instanceof Error && error.message === "API 400") return { error: "Confira o telefone: use DDD e entre 10 e 15 dígitos." };
    return { error: "Não foi possível cadastrar o contato." };
  }
  revalidatePath("/customers");
  return { ok: "Contato cadastrado." };
}

export async function setConsent(customerId: string, contactId: string, optIn: boolean, formData: FormData) {
  await api(`/customers/${customerId}/contacts/${contactId}/consent`, {
    method: "PUT",
    body: JSON.stringify({ optIn, source: String(formData.get("source") ?? "").trim() || null, reason: String(formData.get("reason") ?? "").trim() || null }),
  });
  revalidatePath("/customers");
}
