import { revalidatePath } from "next/cache";
import { api, currentRole, money } from "@/lib/api";
import { canManageFinance, canOperate } from "@/lib/roles";
import SubmitButton from "@/components/submit-button";
import Link from "next/link";
import { randomUUID } from "node:crypto";
import PaymentForm from "./payment-form";
import WhatsAppSend, { type TemplateOption } from "./whatsapp-send";
import BulkSend from "./bulk-send";

type Customer = { id: string; name: string };
type Charge = { id: string; customerId: string; description: string; amount: number; dueDate: string; status: number };
type ChargeDetail = Charge & { payments: { id: string; amount: number; paidAt: string }[]; installments?: { id: string; number: number; amount: number; dueDate: string }[] };
type Template = { id: string; name: string; version: number };
const statuses = ["Aberta", "Em atraso", "Parcial", "Paga", "Cancelada"];
const pillClass = ["info", "bad", "warn", "ok", "warn"];

async function createCharge(formData: FormData) {
  "use server";
  await api("/charges", { method: "POST", body: JSON.stringify({ customerId: formData.get("customerId"), description: formData.get("description"), amount: Number(formData.get("amount")), firstDueDate: formData.get("firstDueDate"), installments: Number(formData.get("installments")) }) });
  revalidatePath("/charges");
  revalidatePath("/dashboard");
}

export default async function ChargesPage({ searchParams }: { searchParams: Promise<{ charge?: string; atrasoPagina?: string; page?: string; status?: string; customerId?: string }> }) {
  const params = await searchParams;
  const page = Math.max(1, Number.parseInt(params.page ?? "1", 10) || 1);
  const status = /^[0-4]$/.test(params.status ?? "") ? params.status : undefined;
  const customerId = /^[\da-f-]{36}$/i.test(params.customerId ?? "") ? params.customerId : undefined;
  const filters = { ...(status ? { status } : {}), ...(customerId ? { customerId } : {}) };
  let charges: Charge[] = [], customers: Customer[] = [];
  let failed = false;
  try { [charges, customers] = await Promise.all([api<Charge[]>(`/charges?${new URLSearchParams({ ...filters, page: String(page) })}`), api<Customer[]>("/customers")]); } catch { failed = true; }
  const byId = new Map(customers.map(customer => [customer.id, customer.name]));
  const { charge: selectedId, atrasoPagina } = params;
  const overduePage = /^\d{1,4}$/.test(atrasoPagina ?? "") ? Math.max(Number(atrasoPagina), 1) : 1;
  const pageHref = (target: number) => {
    const query = new URLSearchParams();
    if (selectedId) query.set("charge", selectedId);
    if (target > 1) query.set("atrasoPagina", String(target));
    return `/charges${query.size ? `?${query}` : ""}#bulk`;
  };
  let selected: ChargeDetail | null = null;
  if (selectedId && /^[\da-f-]{36}$/i.test(selectedId)) {
    try { selected = await api<ChargeDetail>(`/charges/${selectedId}`); } catch { /* A mensagem abaixo permite tentar novamente. */ }
  }
  // Falha ao ler /tenant/me vira "Viewer": as ações de envio ficam ocultas.
  const role = await currentRole();
  const canSend = canOperate(role);
  const canBulk = canManageFinance(role);
  // A lista geral traz só as 50 primeiras por vencimento; o lote busca as em atraso separadamente.
  let overdueCharges: Charge[] = [];
  let overdueFailed = false;
  if (canBulk) {
    try { overdueCharges = await api<Charge[]>(`/charges?status=1&page=${overduePage}`); } catch { overdueFailed = true; }
  }
  const hasNextOverdue = overdueCharges.length >= 50;
  const sendable = !!selected && selected.status !== 3 && selected.status !== 4;
  let templates: TemplateOption[] = [];
  if (canSend && (sendable || (canBulk && overdueCharges.length > 0))) {
    try {
      const all = await api<Template[]>("/message-templates");
      const latest = new Map<string, Template>();
      for (const template of all) { const current = latest.get(template.name); if (!current || template.version > current.version) latest.set(template.name, template); }
      templates = [...latest.values()].map(template => ({ id: template.id, label: `${template.name} · v${template.version}` }));
    } catch { /* Sem templates, os formulários mostram o aviso de cadastro. */ }
  }
  const installmentOptions = (selected?.installments ?? []).map(item => ({ id: item.id, number: item.number, amount: money(item.amount), dueDate: new Date(`${item.dueDate}T00:00:00`).toLocaleDateString("pt-BR") }));
  const paid = selected ? selected.payments.reduce((sum, payment) => sum + Math.round(payment.amount * 100), 0) / 100 : 0;
  const balance = selected ? (Math.round(selected.amount * 100) - Math.round(paid * 100)) / 100 : 0;

  return (
    <>
      <div className="page-header">
        <div>
          <p className="eyebrow">Carteira de títulos</p>
          <h1>Cobranças</h1>
          <p className="muted">Crie cobranças à vista ou parceladas e acompanhe cada vencimento.</p>
        </div>
      </div>
      {selectedId && !selected && <p className="error" role="alert">Não foi possível carregar os pagamentos. Selecione a cobrança novamente.</p>}
      {selected && <section className="card form" id="payments" aria-labelledby="payment-title" style={{ marginBottom: "1.5rem" }}>
        <div className="table-card-header">
          <h2 id="payment-title">Pagamentos — {selected.description}</h2>
          <Link className="btn btn-secondary" href="/charges">Fechar</Link>
        </div>
        <p>Total: {money(selected.amount)} · Recebido: {money(paid)} · Saldo: {money(balance)}</p>
        <p><span className={`pill ${pillClass[selected.status] ?? ""}`}>{statuses[selected.status]}</span></p>
        {selected.status !== 3 && selected.status !== 4 && balance > 0 && <PaymentForm key={selected.id} chargeId={selected.id} balance={balance} externalId={randomUUID()} />}
        {selected.status === 3 && <p className="success" role="status">Cobrança quitada. Baixa concluída.</p>}
        {canSend && sendable && <WhatsAppSend key={selected.id} chargeId={selected.id} templates={templates} installments={installmentOptions} />}
        <h2>Histórico de pagamentos</h2>
        {selected.payments.length === 0 ? <p className="muted">Nenhum pagamento registrado.</p> : <ul className="settings-list">
          {selected.payments.map(payment => <li key={payment.id}><time dateTime={payment.paidAt}>{new Date(payment.paidAt).toLocaleString("pt-BR", { timeZone: "America/Sao_Paulo" })} (Brasília)</time><strong>{money(payment.amount)}</strong></li>)}
        </ul>}
      </section>}
      {canBulk && overdueFailed && <p className="error" role="alert">Não foi possível carregar as cobranças em atraso.</p>}
      {canBulk && !failed && !overdueFailed && <BulkSend key={overduePage} page={overduePage} prevHref={overduePage > 1 ? pageHref(overduePage - 1) : null} nextHref={hasNextOverdue ? pageHref(overduePage + 1) : null} charges={overdueCharges.map(charge => ({ id: charge.id, description: charge.description, customer: byId.get(charge.customerId) ?? "—" }))} templates={templates} />}
      <div className="grid split">
        <form className="card form" action={createCharge}>
          <h2>Nova cobrança</h2>
          <label>Cliente
            <select name="customerId" required defaultValue=""><option value="" disabled>Selecione</option>{customers.map(customer => <option key={customer.id} value={customer.id}>{customer.name}</option>)}</select>
          </label>
          <label>Descrição
            <input name="description" required maxLength={200} placeholder="Ex.: Fatura de julho" />
          </label>
          <label>Valor
            <input name="amount" type="number" min="0.01" step="0.01" required placeholder="0,00" />
          </label>
          <label>Primeiro vencimento
            <input name="firstDueDate" type="date" required />
          </label>
          <label>Parcelas
            <input name="installments" type="number" min="1" max="120" defaultValue="1" required />
          </label>
          <SubmitButton disabled={customers.length === 0}>Criar cobrança</SubmitButton>
          {customers.length === 0 && <p className="muted error" role="alert">Cadastre um cliente antes de criar cobranças.</p>}
        </form>
        <section className="card table-wrap" aria-labelledby="charge-list">
          <div className="table-card-header">
            <h2 id="charge-list">Cobranças recentes</h2>
            {!failed && <span className="pill">{charges.length} título{charges.length === 1 ? "" : "s"}</span>}
          </div>
          <form action="/charges" className="search-form">
            <label>Situação<select name="status" defaultValue={status ?? ""}><option value="">Todas</option>{statuses.map((label, index) => <option key={label} value={index}>{label}</option>)}</select></label>
            <label>Cliente<select name="customerId" defaultValue={customerId ?? ""}><option value="">Todos</option>{customers.map(customer => <option key={customer.id} value={customer.id}>{customer.name}</option>)}</select></label>
            <button className="btn btn-secondary" type="submit">Filtrar</button>
          </form>
          {failed ? (
            <p className="error" role="alert">Não foi possível carregar as cobranças.</p>
          ) : charges.length === 0 ? (
            <p className="empty"><strong>Nenhuma cobrança cadastrada</strong>Crie a primeira cobrança ao lado para começar a acompanhar seus vencimentos.</p>
          ) : (
            <table>
              <thead><tr><th>Descrição</th><th>Cliente</th><th>Valor</th><th>Vencimento</th><th>Status</th><th>Ações</th></tr></thead>
              <tbody>{charges.map(charge =>
                <tr key={charge.id}>
                  <td data-label="Descrição">{charge.description}</td>
                  <td data-label="Cliente" className="muted">{byId.get(charge.customerId) ?? "—"}</td>
                  <td data-label="Valor">{money(charge.amount)}</td>
                  <td data-label="Vencimento">{new Date(`${charge.dueDate}T00:00:00`).toLocaleDateString("pt-BR")}</td>
                  <td data-label="Status"><span className={`pill ${pillClass[charge.status] ?? ""}`}>{statuses[charge.status] ?? "Desconhecido"}</span></td>
                  <td data-label="Ações"><Link className="btn btn-secondary" href={`/charges?charge=${charge.id}#payments`}>{charge.status === 3 || charge.status === 4 ? "Ver pagamentos" : "Registrar pagamento"}</Link></td>
                </tr>
              )}</tbody>
            </table>
          )}
          {!failed && <nav className="actions" aria-label="Paginação de cobranças">{page > 1 && <Link className="btn btn-secondary" href={`/charges?${new URLSearchParams({ ...filters, page: String(page - 1) })}`}>Página anterior</Link>}{charges.length === 50 && <Link className="btn btn-secondary" href={`/charges?${new URLSearchParams({ ...filters, page: String(page + 1) })}`}>Próxima página</Link>}</nav>}
        </section>
      </div>
    </>
  );
}
