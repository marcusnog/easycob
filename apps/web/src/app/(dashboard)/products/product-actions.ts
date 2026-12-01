"use server";

import { revalidatePath } from "next/cache";
import { api } from "@/lib/api";

export type ProductState = { error?: string; ok?: string } | null;

function parsePrice(raw: FormDataEntryValue | null) {
  const text = String(raw ?? "").trim().replace(",", ".");
  const value = Number(text);
  return text && Number.isFinite(value) ? value : null;
}

function readProduct(formData: FormData): { error: string } | { body: string } {
  const name = String(formData.get("name") ?? "").trim();
  const description = String(formData.get("description") ?? "").trim();
  const unitPrice = parsePrice(formData.get("unitPrice"));
  if (!name) return { error: "Informe o nome do produto." };
  if (unitPrice === null || unitPrice < 0.01) return { error: "Informe um preço de pelo menos 0,01." };
  return { body: JSON.stringify({ name, description: description || null, unitPrice }) };
}

function failure(error: unknown, verb: string): ProductState {
  const message = error instanceof Error ? error.message : "";
  if (message === "API 403") return { error: `Você não tem permissão para ${verb} produtos.` };
  if (message === "API 400") return { error: "Confira os dados: nome até 120 caracteres, descrição até 500 e preço de pelo menos 0,01." };
  if (message === "API 404") return { error: "Produto não encontrado. Atualize a página." };
  return { error: `Não foi possível ${verb} o produto.` };
}

export async function createProduct(_previous: ProductState, formData: FormData): Promise<ProductState> {
  const parsed = readProduct(formData);
  if ("error" in parsed) return { error: parsed.error };
  try { await api("/products", { method: "POST", body: parsed.body }); } catch (error) { return failure(error, "cadastrar"); }
  revalidatePath("/products");
  return { ok: "Produto cadastrado." };
}

export async function updateProduct(id: string, _previous: ProductState, formData: FormData): Promise<ProductState> {
  const parsed = readProduct(formData);
  if ("error" in parsed) return { error: parsed.error };
  try { await api(`/products/${id}`, { method: "PUT", body: parsed.body }); } catch (error) { return failure(error, "editar"); }
  revalidatePath("/products");
  return { ok: "Produto atualizado." };
}

export async function archiveProduct(id: string, _previous: ProductState): Promise<ProductState> {
  void _previous;
  try { await api(`/products/${id}`, { method: "DELETE" }); } catch (error) { return failure(error, "arquivar"); }
  revalidatePath("/products");
  return { ok: "Produto arquivado." };
}
