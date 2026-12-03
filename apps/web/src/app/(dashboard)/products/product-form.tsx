"use client";

import { useActionState, useState } from "react";
import SubmitButton from "@/components/submit-button";
import type { Product } from "@/lib/products";
import { saveProduct } from "./actions";

export default function ProductForm({ product }: { product?: Product }) {
  const [state, action] = useActionState(saveProduct.bind(null, product?.id ?? null), null);
  const [name, setName] = useState(product?.name ?? "");
  const [description, setDescription] = useState(product?.description ?? "");
  const [price, setPrice] = useState(product ? (product.defaultPriceCents / 100).toFixed(2) : "");
  const [active, setActive] = useState(product?.active ?? true);
  return <form className="card form" action={action}>
    <h2>{product ? "Editar produto" : "Novo produto"}</h2>
    <label>Nome<input name="name" required maxLength={160} value={name} onChange={event => setName(event.target.value)} /></label>
    <label>Descrição<textarea name="description" value={description} onChange={event => setDescription(event.target.value)} /></label>
    <label>Preço mensal (R$)<input name="price" required inputMode="decimal" value={price} onChange={event => setPrice(event.target.value)} /></label>
    <label className="check"><input name="active" type="checkbox" checked={active} onChange={event => setActive(event.target.checked)} /> Produto ativo</label>
    {state?.error && <p role="alert" className="error">{state.error}</p>}
    {state?.ok && <p role="status" className="success">{state.ok}</p>}
    <SubmitButton>Salvar produto</SubmitButton>
  </form>;
}
