"use server";

import { randomUUID } from "node:crypto";
import { revalidatePath } from "next/cache";
import { apiResponse } from "@/lib/api";
import { cancelReasonLabel } from "../messages/labels";

const guid = /^[\da-f-]{36}$/i;

export type PreviewState = {
  error?: string;
  preview?: {
    chargeId: string;
    messageTemplateId: string;
    installmentId: string;
    idempotencyKey: string;
    parameters: { field: string; value: string }[];
    text?: string;
    ineligibleReason?: string;
  };
} | null;
export type SendState = { error?: string; ok?: string } | null;
export type BulkResult = { chargeId: string; result: "scheduled" | "skipped" | "invalid"; reason?: string; messageId?: string };
export type BulkState = { error?: string; results?: BulkResult[] } | null;

const forbidden = "Seu perfil não pode enviar cobranças por WhatsApp.";

export async function previewMessage(chargeId: string, _previous: PreviewState, formData: FormData): Promise<PreviewState> {
  const messageTemplateId = String(formData.get("messageTemplateId") ?? "");
  const installmentId = String(formData.get("installmentId") ?? "");
  if (!guid.test(chargeId) || !guid.test(messageTemplateId) || (installmentId && !guid.test(installmentId)))
    return { error: "Selecione um template válido e tente novamente." };
  let response: Response;
  try {
    response = await apiResponse("/messages/preview", { method: "POST", body: JSON.stringify({ chargeId, messageTemplateId, installmentId: installmentId || null }) });
  } catch { return { error: "Não foi possível pré-visualizar a mensagem. Verifique sua conexão e tente novamente." }; }
  if (response.status === 403) return { error: forbidden };
  if (response.status === 404) return { error: "Cobrança ou template não encontrado. Atualize a página." };
  if (response.status === 400) return { error: "Parcela inválida para esta cobrança. Selecione outra parcela." };
  if (!response.ok) return { error: "Não foi possível pré-visualizar a mensagem. Tente novamente." };
  const body = await response.json() as { installmentId: string; parameters: { field: string; value: string }[]; text?: string | null; ineligibleReason?: string | null };
  return {
    preview: {
      chargeId,
      messageTemplateId,
      installmentId: body.installmentId,
      idempotencyKey: randomUUID(),
      parameters: body.parameters ?? [],
      text: body.text ?? undefined,
      ineligibleReason: body.ineligibleReason ?? undefined,
    },
  };
}

export async function sendMessage(_previous: SendState, formData: FormData): Promise<SendState> {
  const chargeId = String(formData.get("chargeId") ?? "");
  const messageTemplateId = String(formData.get("messageTemplateId") ?? "");
  const installmentId = String(formData.get("installmentId") ?? "");
  const key = String(formData.get("idempotencyKey") ?? "");
  if (!guid.test(chargeId) || !guid.test(messageTemplateId) || !guid.test(installmentId) || !guid.test(key))
    return { error: "Pré-visualize a mensagem novamente antes de confirmar." };
  let response: Response;
  try {
    response = await apiResponse("/messages/manual", {
      method: "POST",
      headers: { "Idempotency-Key": key },
      body: JSON.stringify({ chargeId, messageTemplateId, installmentId }),
    });
  } catch { return { error: "Não foi possível confirmar o envio. Confira a lista de mensagens antes de tentar novamente." }; }
  if (response.status === 403) return { error: forbidden };
  if (response.status === 404) return { error: "Cobrança ou template não encontrado. Atualize a página." };
  if (response.status === 409) return { error: "Esta parcela já recebeu esse template nas últimas 24 horas ou há um envio pendente." };
  if (response.status === 422) {
    const problem = await response.json().catch(() => null) as { reason?: string } | null;
    return { error: `Envio não permitido: ${problem?.reason ? cancelReasonLabel(problem.reason) : "cobrança inelegível"}.` };
  }
  if (response.status === 400) return { error: "Dados do envio inválidos. Pré-visualize novamente." };
  if (!response.ok) return { error: "Não foi possível confirmar o envio. Confira a lista de mensagens antes de tentar novamente." };
  revalidatePath("/messages");
  return { ok: "Mensagem agendada para envio. Acompanhe o status em Mensagens." };
}

export async function sendBulk(_previous: BulkState, formData: FormData): Promise<BulkState> {
  const messageTemplateId = String(formData.get("messageTemplateId") ?? "");
  const chargeIds = [...new Set(formData.getAll("chargeId").map(String))];
  if (!guid.test(messageTemplateId)) return { error: "Selecione um template." };
  if (chargeIds.length === 0) return { error: "Selecione ao menos uma cobrança." };
  if (chargeIds.length > 200) return { error: "Selecione no máximo 200 cobranças por envio." };
  if (chargeIds.some(id => !guid.test(id))) return { error: "Seleção inválida. Atualize a página e tente novamente." };
  let response: Response;
  try {
    response = await apiResponse("/messages/bulk", { method: "POST", body: JSON.stringify({ messageTemplateId, chargeIds }) });
  } catch { return { error: "Não foi possível enviar o lote. Verifique sua conexão e confira as mensagens antes de repetir." }; }
  if (response.status === 403) return { error: "Apenas Owner, Admin e Finance podem enviar cobranças em lote." };
  if (response.status === 404) return { error: "Template não encontrado. Atualize a página." };
  if (!response.ok) return { error: "Não foi possível enviar o lote. Confira as mensagens antes de repetir." };
  revalidatePath("/messages");
  return { results: await response.json() as BulkResult[] };
}
