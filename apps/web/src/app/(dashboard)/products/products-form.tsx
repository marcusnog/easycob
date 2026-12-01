"use client";

import Link from "next/link";
import { useActionState } from "react";
import SubmitButton from "@/components/submit-button";
import { archiveProduct, createProduct, updateProduct } from "./product-actions";

type ProductValues = { id: string; name: string; description?: string | null; unitPrice: number };

export default function ProductForm({ product }: { product?: ProductValues }) {
  const [state, action] = useActionState(product ? updateProduct.bind(null, product.id) : createProduct, null);
  return (
    <form className="form" action={action} key={product?.id ?? "new"}>
      <h2>{product ? `Editar — ${product.name}` : "Novo produto"}</h2>
      <label>Nome
        <input name="name" required maxLength={120} defaultValue={product?.name} placeholder="Ex.: Mensalidade plano básico" />
      </label>
      <label>Descrição
        <textarea name="description" maxLength={500} rows={3} defaultValue={product?.description ?? ""} />
        <small>Opcional, até 500 caracteres.</small>
      </label>
      <label>Preço (R$)
        <input name="unitPrice" required inputMode="decimal" defaultValue={product ? String(product.unitPrice) : ""} placeholder="Ex.: 99.90" />
        <small>Use ponto ou vírgula para os centavos.</small>
      </label>
      {state?.error && <p className="error" role="alert">{state.error}</p>}
      {state?.ok && <p className="success" role="status">{state.ok}</p>}
      <div className="actions">
        <SubmitButton>{product ? "Salvar alterações" : "Cadastrar produto"}</SubmitButton>
        {product && <Link className="btn btn-secondary" href="/products">Cancelar</Link>}
      </div>
    </form>
  );
}

export function ArchiveButton({ id, name }: { id: string; name: string }) {
  const [state, action, pending] = useActionState(archiveProduct.bind(null, id), null);
  return (
    <form action={action}>
      <button className="btn btn-secondary" type="submit" disabled={pending} aria-label={`Arquivar ${name}`}>Arquivar</button>
      {state?.error && <p className="error" role="alert">{state.error}</p>}
    </form>
  );
}
