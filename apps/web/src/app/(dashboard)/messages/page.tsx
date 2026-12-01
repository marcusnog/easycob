import Link from "next/link";
import { api } from "@/lib/api";
import { canRetryMessages, isAdmin, toRole, type Role } from "@/lib/roles";
import ConfigForms from "./config-forms";
import { retryMessage, setRuleActive } from "./actions";
import ReconciliationForm from "./reconciliation-form";
import { cancelReasonLabel } from "./labels";

type Message = {
  id: string; chargeId?: string | null; chargeDescription?: string | null; installmentId?: string | null; installmentNumber?: number | null; installmentCount?: number | null; status: number; origin: number; scheduledAt: string; sentAt?: string; attempts: number;
  failureCode?: string; cancelReason?: string | null; templateName?: string | null; templateVersion?: number | null;
};
type Template = { id: string; name: string; metaTemplateId: string; language: string; version: number };
type Rule = { id: string; name: string; messageTemplateId: string; daysOffset: number; active: boolean };
const statuses = ["Pendente", "Enviada", "Entregue", "Lida", "Falhou", "Enviando", "Cancelada"];
const pillClass = ["warn", "info", "ok", "ok", "bad", "info", ""];
const origins = ["Régua", "Manual", "Lote"];

export default async function MessagesPage() {
  let messages: Message[] = [];
  let templates: Template[] = [], rules: Rule[] = [], fields: string[] = [];
  let role: Role = "Viewer";
  let failed = false;
  try {
    let me: { role: string };
    [messages, templates, rules, me, fields] = await Promise.all([api<Message[]>("/messages"), api<Template[]>("/message-templates"), api<Rule[]>("/collection-rules"), api<{ role: string }>("/tenant/me"), api<string[]>("/message-templates/fields")]);
    role = toRole(me.role);
  } catch { failed = true; }
  const templateNames = new Map(templates.map(template => [template.id, `${template.name} · v${template.version}`]));

  return (
    <>
      <div className="page-header">
        <div>
          <p className="eyebrow">Régua de cobrança</p>
          <h1>Mensagens</h1>
          <p className="muted">Acompanhe as cobranças enviadas pelo WhatsApp e o estado de cada envio.</p>
        </div>
      </div>
      {isAdmin(role) && <>
        <ConfigForms templates={templates} fields={fields} />
        <section className="card table-wrap" style={{ margin: "1.5rem 0" }} aria-labelledby="rules-list">
          <div className="table-card-header"><h2 id="rules-list">Regras da régua</h2><span className="pill">{rules.length} regra(s)</span></div>
          {rules.length === 0 ? <p className="muted">Nenhuma regra configurada.</p> : <table>
            <thead><tr><th>Nome</th><th>Template</th><th>Quando</th><th>Status</th><th>Ação</th></tr></thead>
            <tbody>{rules.map(rule => <tr key={rule.id}>
              <td data-label="Nome">{rule.name}</td>
              <td data-label="Template">{templateNames.get(rule.messageTemplateId) ?? "—"}</td>
              <td data-label="Quando">{rule.daysOffset === 0 ? "No vencimento" : rule.daysOffset < 0 ? `${Math.abs(rule.daysOffset)} dia(s) antes` : `${rule.daysOffset} dia(s) depois`}</td>
              <td data-label="Status"><span className={`pill ${rule.active ? "ok" : "warn"}`}>{rule.active ? "Ativa" : "Inativa"}</span></td>
              <td data-label="Ação"><form action={setRuleActive.bind(null, rule.id, !rule.active)}><button className="btn btn-secondary" type="submit">{rule.active ? "Desativar" : "Ativar"}</button></form></td>
            </tr>)}</tbody>
          </table>}
        </section>
      </>}
      <section className="card table-wrap">
        <div className="table-card-header">
          <h2>Últimos envios</h2>
          {!failed && <span className="pill">{messages.length === 1 ? "1 mensagem" : `${messages.length} mensagens`}</span>}
        </div>
        {failed ? (
          <p className="error" role="alert">Não foi possível carregar as mensagens.</p>
        ) : messages.length === 0 ? (
          <p className="empty"><strong>Nenhuma mensagem agendada</strong>As cobranças pendentes geram mensagens de WhatsApp automaticamente.</p>
        ) : (
          <table>
            <thead><tr><th>Agendamento</th><th>Cobrança</th><th>Origem</th><th>Template</th><th>Parcela</th><th>Status</th><th>Tentativas</th><th>Motivo</th><th>Ação</th></tr></thead>
            <tbody>{messages.map(message =>
              <tr key={message.id}>
                <td data-label="Agendamento">{new Date(message.scheduledAt).toLocaleString("pt-BR")}</td>
                <td data-label="Cobrança">{message.chargeId ? <Link href={`/charges?charge=${message.chargeId}`}>{message.chargeDescription ?? "Ver cobrança"}</Link> : "—"}</td>
                <td data-label="Origem">{origins[message.origin] ?? "—"}</td>
                <td data-label="Template">{message.templateName ? `${message.templateName} · v${message.templateVersion}` : "—"}</td>
                <td data-label="Parcela">{message.installmentNumber ? `Parcela ${message.installmentNumber}${message.installmentCount ? `/${message.installmentCount}` : ""}` : "—"}</td>
                <td data-label="Status"><span className={`pill ${pillClass[message.status] ?? ""}`}>{statuses[message.status] ?? "Desconhecido"}</span></td>
                <td data-label="Tentativas">{message.attempts}</td>
                <td data-label="Motivo" className="muted">{message.cancelReason ? <span title={message.cancelReason}>{cancelReasonLabel(message.cancelReason)}</span> : message.failureCode || "—"}</td>
                <td data-label="Ação">{message.status === 4 && canRetryMessages(role) ? <form action={retryMessage.bind(null, message.id)}><button className="btn btn-secondary" type="submit">Reenviar</button></form> : message.status === 5 && isAdmin(role) ? <ReconciliationForm messageId={message.id} /> : "—"}</td>
              </tr>
            )}</tbody>
          </table>
        )}
      </section>
    </>
  );
}
