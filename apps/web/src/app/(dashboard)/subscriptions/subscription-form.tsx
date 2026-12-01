"use client";

import { useActionState, useState } from "react";
import SubmitButton from "@/components/submit-button";
import { changeSubscription, createSubscription } from "./subscription-actions";

type ProductOption = { id: string; name: string; unitPrice: number };

export default function SubscriptionForm({ customerId, products }: { customerId: string; products: ProductOption[] }) {
  const [state, action] = useActionState(createSubscription.bind(null, customerId), null);
  const [productId, setProductId] = useState("");
  const [amount, setAmount] = useState("");
  const choose = (id: string) => {
    setProductId(id);
    const product = products.find(item => item.id === id);
    if (product) setAmount(String(product.unitPrice));
  };
  return (
    <form className="form" action={action}>
      <h2>Nova assinatura</h2>
      {products.length === 0 && <p className="muted">Cadastre um produto em Produtos antes de criar assinaturas.</p>}
      <label>Produto
        <select name="productId" required value={productId} onChange={event => choose(event.target.value)}>
          <option value="">Selecione</option>
          {products.map(product => <option key={product.id} value={product.id}>{product.name}</option>)}
        </select>
      </label>
      <label>Valor (R$)
        <input name="amount" required inputMode="decimal" value={amount} onChange={event => setAmount(event.target.value)} />
        <small>Preenchido com o preço do produto; ajuste se precisar.</small>
      </label>
      <label>Dia do vencimento
        <input name="dayOfMonth" type="number" required min={1} max={31} inputMode="numeric" />
      </label>
      <label>Início
        <input name="startDate" type="date" required />
        <small>Deve cair no dia do vencimento.</small>
      </label>
      <label>Término
        <input name="endDate" type="date" />
        <small>Opcional.</small>
      </label>
      {state?.error && <p className="error" role="alert">{state.error}</p>}
      {state?.ok && <p className="success" role="status">{state.ok}</p>}
      <SubmitButton>Criar assinatura</SubmitButton>
    </form>
  );
}

/**
 * Ações da linha. Fica montado para qualquer situação, assim a mensagem de sucesso
 * continua visível mesmo quando os botões somem (ex.: após cancelar).
 */
export function SubscriptionActions({ id, status, description }: { id: string; status: number; description: string }) {
  const [state, action, pending] = useActionState(changeSubscription.bind(null, id), null);
  const open = status === 0 || status === 1;
  return (
    <form action={action}>
      {open && <div className="actions">
        {status === 0 && <button className="btn btn-secondary" type="submit" name="operation" value="pause" disabled={pending} aria-label={`Pausar assinatura ${description}`}>Pausar</button>}
        {status === 1 && <button className="btn btn-secondary" type="submit" name="operation" value="resume" disabled={pending} aria-label={`Retomar assinatura ${description}`}>Retomar</button>}
        <button className="btn btn-danger" type="submit" name="operation" value="cancel" disabled={pending} aria-label={`Cancelar assinatura ${description}`}>Cancelar</button>
      </div>}
      {state?.error && <p className="error" role="alert">{state.error}</p>}
      {state?.ok && <p className="success" role="status">{state.ok}</p>}
    </form>
  );
}
