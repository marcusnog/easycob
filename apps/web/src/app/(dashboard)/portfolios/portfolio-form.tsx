"use client";

import { useActionState } from "react";
import SubmitButton from "@/components/submit-button";
import { savePortfolio } from "./actions";
import type { Portfolio, User } from "./page";

export default function PortfolioForm({ portfolio, users }: { portfolio?: Portfolio; users: User[] }) {
  const [state, action] = useActionState(savePortfolio.bind(null, portfolio?.id ?? null), null);
  return <form className="card form" action={action}>
    <h2>{portfolio ? "Editar carteira" : "Nova carteira"}</h2>
    <label>Nome<input name="name" required maxLength={160} defaultValue={portfolio?.name} /></label>
    <label>Descrição<textarea name="description" defaultValue={portfolio?.description ?? ""} /></label>
    <label>Responsável<select name="responsibleUserId" required defaultValue={portfolio?.responsibleUserId ?? ""}>
      <option value="">Selecione</option>
      {users.map(user => <option key={user.id} value={user.id}>{user.email} ({user.role === "Finance" ? "Financeiro" : "Cobrador"})</option>)}
    </select></label>
    <label><input type="checkbox" name="active" defaultChecked={portfolio?.active ?? true} /> Ativa</label>
    {state?.error && <p className="error" role="alert">{state.error}</p>}
    {state?.ok && <p className="success" role="status">{state.ok}</p>}
    <SubmitButton>Salvar carteira</SubmitButton>
  </form>;
}
