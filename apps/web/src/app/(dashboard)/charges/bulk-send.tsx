"use client";

import { useActionState } from "react";
import SubmitButton from "@/components/submit-button";
import { cancelReasonLabel } from "../messages/labels";
import { sendBulk } from "./whatsapp-actions";
import type { TemplateOption } from "./whatsapp-send";

export type OverdueCharge = { id: string; description: string; customer: string };

const resultLabel = { scheduled: "Agendada", skipped: "Ignorada", invalid: "Inválida" } as const;
const resultPill = { scheduled: "ok", skipped: "warn", invalid: "bad" } as const;

export default function BulkSend({ charges, templates, truncated }: { charges: OverdueCharge[]; templates: TemplateOption[]; truncated: boolean }) {
  const [state, action, pending] = useActionState(sendBulk, null);
  const byId = new Map(charges.map(charge => [charge.id, charge]));

  return (
    <section className="card form" aria-labelledby="bulk-title" style={{ marginBottom: "1.5rem" }}>
      <h2 id="bulk-title">Cobranças em atraso</h2>
      {truncated && <p className="muted">Mostrando as {charges.length} primeiras cobranças em atraso. Envie este lote e atualize a página para ver as demais.</p>}
      {charges.length === 0 ? <p className="muted">Nenhuma cobrança em atraso no momento.</p> : templates.length === 0 ? <p className="muted">Cadastre um template em Mensagens para enviar cobranças em lote.</p> : (
        <form className="form" action={action}>
          <fieldset disabled={pending}>
            <legend>Selecione as cobranças (até 200)</legend>
            {charges.map(charge => <label key={charge.id}>
              <input type="checkbox" name="chargeId" value={charge.id} aria-label={`${charge.description} — ${charge.customer}`} /> {charge.description} — {charge.customer}
            </label>)}
          </fieldset>
          <label>Template
            <select name="messageTemplateId" required defaultValue="" disabled={pending}>
              <option value="" disabled>Selecione</option>
              {templates.map(template => <option key={template.id} value={template.id}>{template.label}</option>)}
            </select>
          </label>
          {state?.error && <p className="error" role="alert">{state.error}</p>}
          <SubmitButton disabled={pending}>{pending ? "Enviando…" : "Enviar cobrança em lote"}</SubmitButton>
        </form>
      )}
      {state?.results && <div role="status">
        <h3>Resultado do lote</h3>
        <ul className="settings-list">
          {state.results.map(item => <li key={item.chargeId}>
            <span>{byId.get(item.chargeId)?.description ?? item.chargeId}</span>
            <strong><span className={`pill ${resultPill[item.result] ?? ""}`}>{resultLabel[item.result] ?? item.result}</span>{item.reason ? ` (${cancelReasonLabel(item.reason)})` : ""}</strong>
          </li>)}
        </ul>
      </div>}
    </section>
  );
}
