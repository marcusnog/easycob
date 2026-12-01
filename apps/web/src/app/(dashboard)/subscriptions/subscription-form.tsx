"use client";

import { useActionState, useState } from "react";
import SubmitButton from "@/components/submit-button";
import {
  cancelSubscription, createSubscription, pauseSubscription, resumeSubscription,
} from "./subscription-actions";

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

type Operation = "pause" | "resume" | "cancel";
const operations = {
  pause: { run: pauseSubscription, label: "Pausar", style: "btn-secondary" },
  resume: { run: resumeSubscription, label: "Retomar", style: "btn-secondary" },
  cancel: { run: cancelSubscription, label: "Cancelar", style: "btn-danger" },
};

export function SubscriptionAction({ id, operation, description }: { id: string; operation: Operation; description: string }) {
  const { run, label, style } = operations[operation];
  const [state, action, pending] = useActionState(run.bind(null, id), null);
  return (
    <form action={action}>
      <button className={`btn ${style}`} type="submit" disabled={pending} aria-label={`${label} assinatura ${description}`}>{label}</button>
      {state?.error && <p className="error" role="alert">{state.error}</p>}
    </form>
  );
}
