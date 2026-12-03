"use client";

import { useActionState, useState } from "react";
import SubmitButton from "@/components/submit-button";
import { saveCustomer } from "./customer-actions";

export default function CustomerForm({ customer }: { customer?: { id: string; name: string; document?: string } }) {
  const [state, action] = useActionState(saveCustomer.bind(null, customer?.id ?? null), null);
  const [name, setName] = useState(customer?.name ?? "");
  const [document, setDocument] = useState(customer?.document ?? "");
  return <form className="card form" action={action}>
    <h2>{customer ? "Editar cliente" : "Novo cliente"}</h2>
    <label>Nome<input name="name" required maxLength={160} autoComplete="name" value={name} onChange={event => setName(event.target.value)} /></label>
    <label>CPF ou CNPJ<input name="document" maxLength={30} inputMode="numeric" value={document} onChange={event => setDocument(event.target.value)} /><small>Opcional — facilita a localização do cliente.</small></label>
    {state?.error && <p className="error" role="alert">{state.error}</p>}
    {state?.ok && <p className="success" role="status">{state.ok}</p>}
    <SubmitButton>{customer ? "Salvar alterações" : "Cadastrar cliente"}</SubmitButton>
  </form>;
}
