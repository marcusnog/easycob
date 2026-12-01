import Link from "next/link";
import { api, civilDate, currentRole, money } from "@/lib/api";
import { canManageFinance } from "@/lib/roles";
import { SubscriptionActions } from "./subscription-form";
import { subscriptionPill, subscriptionStatuses } from "./labels";

type Subscription = {
  id: string; customerId: string; productId: string; description: string; amount: number;
  dayOfMonth: number; nextDueDate: string; endDate?: string | null; status: number;
};
type Customer = { id: string; name: string };

export default async function SubscriptionsPage({ searchParams }: { searchParams: Promise<{ status?: string; page?: string }> }) {
  const params = await searchParams;
  const status = /^[0-3]$/.test(params.status ?? "") ? params.status : undefined;
  const requestedPage = Number(params.page ?? 1);
  const page = Number.isInteger(requestedPage) && requestedPage > 0 ? requestedPage : 1;
  const query = (target: number) => new URLSearchParams({ ...(status ? { status } : {}), page: String(target) }).toString();
  const role = await currentRole();
  const canWrite = canManageFinance(role);
  let subscriptions: Subscription[] = [];
  let failed = false;
  try { subscriptions = await api<Subscription[]>(`/subscriptions?${query(page)}`); } catch { failed = true; }
  // Busca cada cliente da página por id (no máximo 50); arquivado ou inexistente (404) vira "—".
  const customerIds = [...new Set(subscriptions.map(item => item.customerId))].slice(0, 50);
  const found = await Promise.all(customerIds.map(async id => {
    try { return await api<Customer>(`/customers/${id}`); } catch { return null; }
  }));
  const names = new Map(found.flatMap(customer => customer ? [[customer.id, customer.name] as const] : []));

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
          <p className="empty"><strong>{page > 1 ? "Nenhuma assinatura nesta página" : "Nenhuma assinatura encontrada"}</strong>Crie uma assinatura a partir da tela de <Link href="/customers">Clientes</Link>.</p>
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
                {canWrite && <td data-label="Ações"><SubscriptionActions id={item.id} status={item.status} description={item.description} /></td>}
              </tr>
            ))}</tbody>
          </table>
        )}
        {!failed && (page > 1 || subscriptions.length === 50) && <nav className="pagination" aria-label="Paginação das assinaturas">
          {page > 1 && <Link className="btn btn-secondary" href={`/subscriptions?${query(page - 1)}`}>Anterior</Link>}
          {subscriptions.length === 50 && <Link className="btn btn-secondary" href={`/subscriptions?${query(page + 1)}`}>Próxima</Link>}
        </nav>}
      </section>
    </>
  );
}
