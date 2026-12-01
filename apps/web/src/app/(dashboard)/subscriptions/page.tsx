import Link from "next/link";
import { api, civilDate, currentRole, money } from "@/lib/api";
import { canManageFinance } from "@/lib/roles";
import { SubscriptionAction } from "./subscription-form";
import { subscriptionPill, subscriptionStatuses } from "./labels";

type Subscription = {
  id: string; customerId: string; productId: string; description: string; amount: number;
  dayOfMonth: number; nextDueDate: string; endDate?: string | null; status: number;
};
type Customer = { id: string; name: string };

export default async function SubscriptionsPage({ searchParams }: { searchParams: Promise<{ status?: string }> }) {
  const params = await searchParams;
  const status = /^[0-3]$/.test(params.status ?? "") ? params.status : undefined;
  const role = await currentRole();
  const canWrite = canManageFinance(role);
  let subscriptions: Subscription[] = [];
  let customers: Customer[] = [];
  let failed = false;
  try {
    [subscriptions, customers] = await Promise.all([
      api<Subscription[]>(`/subscriptions${status ? `?status=${status}` : ""}`),
      api<Customer[]>("/customers"),
    ]);
  } catch { failed = true; }
  const names = new Map(customers.map(customer => [customer.id, customer.name]));

  return (
    <>
      <div className="page-header">
        <div>
          <p className="eyebrow">Recorrência</p>
          <h1>Assinaturas</h1>
          <p className="muted">Acompanhe, pause, retome ou cancele as assinaturas. Para criar uma, abra o cliente em Clientes.</p>
        </div>
      </div>
      <section className="card table-wrap" aria-labelledby="subscription-list">
        <div className="table-card-header"><h2 id="subscription-list">Assinaturas</h2></div>
        <form action="/subscriptions" className="search-form">
          <label>Situação
            <select name="status" defaultValue={status ?? ""}>
              <option value="">Todas</option>
              {subscriptionStatuses.map((label, index) => <option key={label} value={index}>{label}</option>)}
            </select>
          </label>
          <button className="btn btn-secondary" type="submit">Filtrar</button>
        </form>
        {failed ? (
          <p className="error" role="alert">Não foi possível carregar as assinaturas.</p>
        ) : subscriptions.length === 0 ? (
          <p className="empty"><strong>Nenhuma assinatura encontrada</strong>Crie uma assinatura a partir da tela de <Link href="/customers">Clientes</Link>.</p>
        ) : (
          <table>
            <thead><tr><th>Cliente</th><th>Descrição</th><th>Valor</th><th>Dia</th><th>Próximo vencimento</th><th>Situação</th>{canWrite && <th>Ações</th>}</tr></thead>
            <tbody>{subscriptions.map(item => (
              <tr key={item.id}>
                <td data-label="Cliente">{names.get(item.customerId) ?? "—"}</td>
                <td data-label="Descrição">{item.description}</td>
                <td data-label="Valor">{money(item.amount)}</td>
                <td data-label="Dia">{item.dayOfMonth}</td>
                <td data-label="Próximo vencimento">{civilDate(item.nextDueDate)}</td>
                <td data-label="Situação"><span className={`pill ${subscriptionPill[item.status] ?? ""}`}>{subscriptionStatuses[item.status] ?? "Desconhecida"}</span></td>
                {canWrite && <td data-label="Ações"><div className="actions">
                  {item.status === 0 && <SubscriptionAction id={item.id} operation="pause" description={item.description} />}
                  {item.status === 1 && <SubscriptionAction id={item.id} operation="resume" description={item.description} />}
                  {(item.status === 0 || item.status === 1) && <SubscriptionAction id={item.id} operation="cancel" description={item.description} />}
                </div></td>}
              </tr>
            ))}</tbody>
          </table>
        )}
      </section>
    </>
  );
}
