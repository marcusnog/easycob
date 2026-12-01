"use client";

import { useActionState } from "react";
import SubmitButton from "@/components/submit-button";
import { cancelReasonLabel, fieldLabel } from "../messages/labels";
import { previewMessage, sendMessage, type PreviewState } from "./whatsapp-actions";

export type TemplateOption = { id: string; label: string };
export type InstallmentOption = { id: string; number: number; amount: string; dueDate: string };

type Preview = NonNullable<NonNullable<PreviewState>["preview"]>;

// Montado com key por prévia: o estado de envio (sucesso/erro) reinicia a cada nova pré-visualização.
function SendConfirm({ preview }: { preview: Preview }) {
  const [sendState, sendAction, sending] = useActionState(sendMessage, null);
  const sent = !!sendState?.ok;
  return (
    <form className="form" action={sendAction}>
      <h3>Pré-visualização</h3>
      {preview.text ? <blockquote>{preview.text}</blockquote> : <ul className="settings-list">
        {preview.parameters.map(parameter => <li key={parameter.field}><span>{fieldLabel(parameter.field)}</span><strong>{parameter.value}</strong></li>)}
      </ul>}
      <input type="hidden" name="chargeId" value={preview.chargeId} />
      <input type="hidden" name="messageTemplateId" value={preview.messageTemplateId} />
      <input type="hidden" name="installmentId" value={preview.installmentId} />
      <input type="hidden" name="idempotencyKey" value={preview.idempotencyKey} />
      {preview.ineligibleReason && <p className="error" role="alert">Envio indisponível: {cancelReasonLabel(preview.ineligibleReason)}.</p>}
      {sendState?.error && <p className="error" role="alert">{sendState.error}</p>}
      {sendState?.ok && <p className="success" role="status">{sendState.ok}</p>}
      <SubmitButton disabled={!!preview.ineligibleReason || sending || sent}>{sending ? "Enviando…" : "Confirmar envio"}</SubmitButton>
    </form>
  );
}

export default function WhatsAppSend({ chargeId, templates, installments }: { chargeId: string; templates: TemplateOption[]; installments: InstallmentOption[] }) {
  const [previewState, previewAction, previewing] = useActionState(previewMessage.bind(null, chargeId), null);
  const preview = previewState?.preview;

  return (
    <section className="form" aria-labelledby="whatsapp-title">
      <h2 id="whatsapp-title">Enviar por WhatsApp</h2>
      {templates.length === 0 ? <p className="muted">Cadastre um template em Mensagens para enviar cobranças.</p> : <>
        <form className="form" action={previewAction}>
          <label>Template
            <select name="messageTemplateId" required defaultValue="" disabled={previewing}>
              <option value="" disabled>Selecione</option>
              {templates.map(template => <option key={template.id} value={template.id}>{template.label}</option>)}
            </select>
          </label>
          <label>Parcela
            <select name="installmentId" defaultValue="" disabled={previewing}>
              <option value="">Mais antiga em aberto</option>
              {installments.map(item => <option key={item.id} value={item.id}>{item.number} — {item.amount} — vence em {item.dueDate}</option>)}
            </select>
          </label>
          {previewState?.error && <p className="error" role="alert">{previewState.error}</p>}
          <SubmitButton className="btn btn-secondary" disabled={previewing}>{previewing ? "Carregando…" : "Pré-visualizar"}</SubmitButton>
        </form>
        {preview && <SendConfirm key={preview.idempotencyKey} preview={preview} />}
      </>}
    </section>
  );
}
