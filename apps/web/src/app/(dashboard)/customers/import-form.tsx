"use client";

import { useActionState } from "react";
import SubmitButton from "@/components/submit-button";
import { importCustomers } from "./import-actions";

export default function ImportForm({ portfolios }: { portfolios: { id: string; name: string; active: boolean }[] }) {
  const [state, action] = useActionState(importCustomers, null);
  const active = portfolios.filter(portfolio => portfolio.active);
  return (
    <form className="card form" action={action}>
      <h2>Importar clientes</h2>
      <label>Carteira<select name="portfolioId" required defaultValue=""><option value="">Selecione uma carteira</option>{active.map(portfolio => <option key={portfolio.id} value={portfolio.id}>{portfolio.name}</option>)}</select></label>
      <label>Arquivo CSV
        <input name="file" type="file" accept=".csv,text/csv" required />
      </label>
      <small className="muted">Cabeçalhos: Name, Document, Phone, Email e WhatsAppOptIn. Limite de 10 MiB.</small>
      {state?.error && <p className="error" role="alert">{state.error}</p>}
      {state?.ok && <p className="success" role="status">{state.ok}</p>}
      {active.length === 0 && <p className="error" role="alert">Nenhuma carteira ativa disponível para importação.</p>}
      <SubmitButton disabled={active.length === 0}>Importar CSV</SubmitButton>
    </form>
  );
}
