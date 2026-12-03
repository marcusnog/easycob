"use client";

import { useActionState, useRef, useState } from "react";
import Link from "next/link";
import SubmitButton from "@/components/submit-button";
import { cents, type Product, type Subscription } from "@/lib/products";
import { createSubscription, endSubscription, monthlyCharge } from "./subscription-actions";

export function SubscriptionForm({ customerId, products }: { customerId: string; products: Product[] }) {
  const [state, action] = useActionState(createSubscription.bind(null, customerId), null);
  const [productId, setProductId] = useState("");
  const [price, setPrice] = useState("");
  const [startDate, setStartDate] = useState("");
  const [firstDueDate, setFirstDueDate] = useState("");
  return <form className="form" action={action}>
    <h3>Vincular produto</h3>
    <label>Produto ativo<select name="productId" required value={productId} onChange={event => { setProductId(event.target.value); const product = products.find(item => item.id === event.target.value); setPrice(product ? (product.defaultPriceCents / 100).toFixed(2) : ""); }}><option value="">Selecione</option>{products.filter(product => product.active).map(product => <option key={product.id} value={product.id}>{product.name}</option>)}</select></label>
    <label>Preço negociado mensal (R$)<input name="price" required inputMode="decimal" value={price} onChange={event => setPrice(event.target.value)} /></label>
    <label>Início<input name="startDate" type="date" required value={startDate} onChange={event => setStartDate(event.target.value)} /></label>
    <label>Primeiro vencimento<input name="firstDueDate" type="date" required value={firstDueDate} onChange={event => setFirstDueDate(event.target.value)} /></label>
    <p className="muted">O valor mensal é integral, sem pró-rata.</p>
    {state?.error && <p className="error" role="alert">{state.error}</p>}{state?.ok && <p className="success" role="status">{state.ok}</p>}
    <SubmitButton>Vincular produto</SubmitButton>
  </form>;
}

export function SubscriptionActions({ subscription }: { subscription: Subscription }) {
  const [preview, previewAction] = useActionState(monthlyCharge.bind(null, subscription.id, false), null);
  const [confirmed, confirmAction] = useActionState(monthlyCharge.bind(null, subscription.id, true), null);
  const [ended, endAction] = useActionState(endSubscription.bind(null, subscription.id), null);
  const [competence, setCompetence] = useState("");
  const [ending, setEnding] = useState(false);
  const [effectiveDate, setEffectiveDate] = useState("");
  const endButton = useRef<HTMLButtonElement>(null);
  const validPreview = preview?.preview?.competence === competence ? preview.preview : null;
  return <div className="form">
    <form className="form" action={previewAction}><label>Competência<input name="competence" type="month" required value={competence} onChange={event => setCompetence(event.target.value)} /></label><SubmitButton>Prévia da mensalidade</SubmitButton></form>
    {preview?.error && <p className="error" role="alert">{preview.error}</p>}
    {validPreview && <div><p>Competência: {validPreview.competence} · Valor: {cents(validPreview.priceCents)} · Vencimento: {validPreview.dueDate}</p>
      <form action={confirmAction}><input type="hidden" name="competence" value={validPreview.competence} /><SubmitButton>Confirmar mensalidade</SubmitButton></form></div>}
    {confirmed?.error && <p className="error" role="alert">{confirmed.error}</p>}
    {confirmed?.preview?.id && <p role="status" className="success">Cobrança disponível. <Link href={`/charges?charge=${confirmed.preview.id}`}>Abrir cobrança</Link></p>}
    {!subscription.endDate && <><button ref={endButton} className="btn btn-secondary" type="button" aria-expanded={ending} onClick={() => setEnding(!ending)}>Encerrar vínculo</button>{ending && <form className="form" action={endAction}><label>Data de efeito<input type="date" name="effectiveDate" required value={effectiveDate} onChange={event => setEffectiveDate(event.target.value)} /></label><p>Vencimentos na data informada e posteriores não poderão ser gerados; o histórico permanece disponível.</p><SubmitButton>Confirmar encerramento</SubmitButton><button className="btn btn-secondary" type="button" onClick={() => { setEnding(false); endButton.current?.focus(); }}>Cancelar</button></form>}</>}
    {ended?.error && <p className="error" role="alert">{ended.error}</p>}{ended?.ok && <p className="success" role="status">{ended.ok}</p>}
  </div>;
}
