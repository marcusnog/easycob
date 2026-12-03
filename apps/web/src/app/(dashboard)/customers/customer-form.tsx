"use client";

import { useActionState, useState } from "react";
import Link from "next/link";
import SubmitButton from "@/components/submit-button";
import { saveCustomer } from "./customer-actions";

export default function CustomerForm({ customer, portfolios }: { customer?: { id: string; name: string; document?: string; portfolioId?: string | null }; portfolios: { id: string; name: string; active: boolean }[] }) {
  const [state, action] = useActionState(saveCustomer.bind(null, customer?.id ?? null), null);
  const [name, setName] = useState(customer?.name ?? "");
  const [document, setDocument] = useState(customer?.document ?? "");
  const [portfolioId, setPortfolioId] = useState(customer?.portfolioId ?? "");
  const available = portfolios.filter(portfolio => portfolio.active || portfolio.id === customer?.portfolioId);
  return <form className="card form" action={action}>
    <h2>{customer ? "Editar cliente" : "Novo cliente"}</h2>
    <label>Nome<input name="name" required maxLength={160} autoComplete="name" value={name} onChange={event => setName(event.target.value)} /></label>
    <label>CPF ou CNPJ<input name="document" required={!customer} maxLength={18} inputMode="numeric" value={document} onChange={event => setDocument(event.target.value)} /><small>Informe um CPF ou CNPJ válido.</small></label>
    <label>Carteira<select name="portfolioId" required value={portfolioId} onChange={event => setPortfolioId(event.target.value)}><option value="">Selecione uma carteira</option>{available.map(portfolio => <option key={portfolio.id} value={portfolio.id}>{portfolio.name}{portfolio.active ? "" : " (inativa)"}</option>)}</select></label>
    {available.length === 0 && <p className="error" role="alert">Nenhuma carteira ativa disponível para seu perfil. Peça a um administrador para atribuir uma carteira ativa.</p>}
    {state?.error && <p className="error" role="alert">{state.error}</p>}
    {state?.customerId && <Link href={`/customers?customer=${state.customerId}`}>Ver cliente existente</Link>}
    {state?.ok && <p className="success" role="status">{state.ok}</p>}
    <SubmitButton disabled={available.length === 0}>{customer ? "Salvar alterações" : "Cadastrar cliente"}</SubmitButton>
  </form>;
}
