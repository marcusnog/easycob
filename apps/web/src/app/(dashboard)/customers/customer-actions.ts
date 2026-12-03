"use server";

import { revalidatePath } from "next/cache";
import { apiResponse } from "@/lib/api";

export type CustomerState = { error?: string; ok?: string; customerId?: string } | null;

function validDocument(value: string) {
  const digits = value.replace(/\D/g, "");
  if (!/^(\d{11}|\d{14})$/.test(digits) || /^(\d)\1+$/.test(digits)) return false;
  const check = (base: string, weights: number[]) => {
    const remainder = [...base].reduce((sum, digit, index) => sum + Number(digit) * weights[index], 0) % 11;
    return remainder < 2 ? 0 : 11 - remainder;
  };
  const weights = digits.length === 11 ? [10, 9, 8, 7, 6, 5, 4, 3, 2] : [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
  const base = digits.slice(0, -2);
  const first = check(base, weights);
  return first === Number(digits.at(-2)) && check(base + first, [weights[0] + 1, ...weights]) === Number(digits.at(-1));
}

export async function saveCustomer(id: string | null, _previous: CustomerState, data: FormData): Promise<CustomerState> {
  const document = String(data.get("document") ?? "").trim();
  if ((!id || document) && !validDocument(document)) return { error: "Informe um CPF ou CNPJ válido." };
  if (!data.get("portfolioId")) return { error: "Selecione uma carteira." };
  try {
    const response = await apiResponse(id ? `/customers/${id}` : "/customers", {
      method: id ? "PUT" : "POST",
      body: JSON.stringify({ name: String(data.get("name") ?? "").trim(), document: document || null, portfolioId: String(data.get("portfolioId") ?? "") }),
    });
    if (response.status === 409) {
      const conflict = await response.json().catch(() => null) as { customerId?: unknown } | null;
      const customerId = typeof conflict?.customerId === "string" && /^[\da-f-]{36}$/i.test(conflict.customerId) ? conflict.customerId : undefined;
      return { error: "Este documento já está cadastrado para outro cliente.", customerId };
    }
    if (!response.ok) throw new Error(`API ${response.status}`);
  } catch (error) {
    if (error instanceof Error && error.message === "API 403") return { error: "Você não tem permissão para alterar clientes." };
    return { error: "Não foi possível salvar o cliente. Confira os dados e tente novamente." };
  }
  revalidatePath("/customers");
  revalidatePath("/charges");
  return { ok: id ? "Cliente atualizado." : "Cliente cadastrado." };
}
