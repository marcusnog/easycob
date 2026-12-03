import Link from "next/link";
import { api, currentRole, money } from "@/lib/api";
import { isAdmin } from "@/lib/roles";
import PortfolioForm from "./portfolio-form";

export type Portfolio = { id: string; name: string; description: string | null; responsibleUserId: string; active: boolean; customerCount: number; openAmount: number };
export type User = { id: string; email: string; role: string; active: boolean };

export default async function PortfoliosPage({ searchParams }: { searchParams: Promise<{ page?: string; active?: string; edit?: string }> }) {
  const params = await searchParams;
  const page = Math.max(1, Number.parseInt(params.page ?? "1", 10) || 1);
  const active = params.active === "true" || params.active === "false" ? params.active : "";
  const query = new URLSearchParams({ page: String(page), ...(active ? { active } : {}) });
  const link = (nextPage: number) => `/portfolios?${new URLSearchParams({ page: String(nextPage), ...(active ? { active } : {}) })}`;
  const role = await currentRole();
  let portfolios: Portfolio[] = [];
  let users: User[] = [];
  let selected: Portfolio | undefined;
  let failed = false;
  try {
    portfolios = await api<Portfolio[]>(`/portfolios?${query}`);
    if (isAdmin(role)) users = await api<User[]>("/tenant/users");
    if (isAdmin(role) && params.edit && /^[\da-f-]{36}$/i.test(params.edit)) selected = await api<Portfolio>(`/portfolios/${params.edit}`);
  } catch { failed = true; }
  const eligibleUsers = users.filter(user => user.active && (user.role === "Collector" || user.role === "Finance"));
  return <>
    <div className="page-header"><div><p className="eyebrow">Cobrança</p><h1>Carteiras</h1><p className="muted">Organize clientes e acompanhe os valores em aberto.</p></div></div>
    <div className="grid split">
      {isAdmin(role) && !failed && (params.edit && !selected ? <p className="error" role="alert">Não foi possível carregar a carteira.</p> : <PortfolioForm key={selected?.id ?? "new"} portfolio={selected} users={eligibleUsers} />)}
      <section className="card table-wrap" aria-labelledby="portfolio-list"><h2 id="portfolio-list">Carteiras cadastradas</h2>
        <form action="/portfolios" className="search-form"><label>Situação<select name="active" defaultValue={active}><option value="">Todas</option><option value="true">Ativas</option><option value="false">Inativas</option></select></label><button className="btn btn-secondary">Filtrar</button></form>
        {failed ? <p className="error" role="alert">Não foi possível carregar as carteiras.</p> : portfolios.length === 0 ? <p className="empty">Nenhuma carteira nesta página.</p> : <table><thead><tr><th>Carteira</th><th>Responsável</th><th>Clientes</th><th>Em aberto</th><th>Situação</th><th>Ações</th></tr></thead><tbody>{portfolios.map(portfolio => <tr key={portfolio.id}><td data-label="Carteira">{portfolio.name}</td><td data-label="Responsável">{users.find(user => user.id === portfolio.responsibleUserId)?.email ?? portfolio.responsibleUserId}</td><td data-label="Clientes">{portfolio.customerCount}</td><td data-label="Em aberto">{money(portfolio.openAmount)}</td><td data-label="Situação">{portfolio.active ? "Ativa" : "Inativa"}</td><td data-label="Ações">{isAdmin(role) && <Link className="btn btn-secondary" href={`/portfolios?${query}&edit=${portfolio.id}`}>Editar</Link>}</td></tr>)}</tbody></table>}
        {!failed && <nav className="actions" aria-label="Paginação de carteiras">{page > 1 && <Link className="btn btn-secondary" href={link(page - 1)}>Página anterior</Link>}{portfolios.length === 50 && <Link className="btn btn-secondary" href={link(page + 1)}>Próxima página</Link>}</nav>}
      </section>
    </div>
  </>;
}
