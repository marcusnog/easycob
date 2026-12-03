import { api, money } from "@/lib/api";
import { canManageFinance, canOperate, isAdmin, toRole } from "@/lib/roles";
import CustomerForm from "./customer-form";
import Link from "next/link";
import ContactForm from "./contact-form";
import { setConsent } from "./contact-actions";
import ImportForm from "./import-form";
import LifecycleForm from "./lifecycle-form";
import { cents, type Product, type Subscription } from "@/lib/products";
import { SubscriptionActions, SubscriptionForm } from "./subscription-forms";

type Customer = { id: string; name: string; document?: string; portfolioId?: string | null; collectionIneligibleReason?: string | null; createdAt: string };
type Contact = { id: string; phone?: string; email?: string; whatsAppOptIn: boolean; consentAt?: string; optOutAt?: string };
type CustomerDetail = Customer & { contacts: Contact[] };
type CurrentUser = { role: string };
type Charge = { id: string; customerId: string; subscriptionId: string | null; description: string; amount: number; dueDate: string; status: number };
type Message = { id: string; status: number; scheduledAt: string; chargeDescription?: string | null; templateName?: string | null };
const messageStatuses = ["Pendente", "Enviada", "Entregue", "Lida", "Falhou", "Enviando", "Cancelada"];

export default async function CustomersPage({ searchParams }: { searchParams: Promise<{ customer?: string; search?: string; page?: string; withoutPortfolio?: string; historySubscription?: string; historyPage?: string; messagePage?: string }> }) {
  const params = await searchParams;
  let customers: Customer[] = [];
  let currentUser: CurrentUser | null = null;
  let failed = false;
  const portfolios: { id: string; name: string; active: boolean }[] = [];
  let portfoliosFailed = false;
  const query = params.search?.trim();
  const withoutPortfolio = params.withoutPortfolio === "true";
  const page = Math.max(1, Number.parseInt(params.page ?? "1", 10) || 1);
  const pageLink = (n: number) => `/customers?${new URLSearchParams({ ...(query ? { search: query } : {}), ...(withoutPortfolio ? { withoutPortfolio: "true" } : {}), page: String(n) })}`;
  try { [customers, currentUser] = await Promise.all([api<Customer[]>(`/customers?${new URLSearchParams({ ...(query ? { search: query } : {}), ...(withoutPortfolio ? { withoutPortfolio: "true" } : {}), page: String(page) })}`), api<CurrentUser>("/tenant/me")]); } catch { failed = true; }
  const role = toRole(currentUser?.role);
  if (canOperate(role)) {
    try {
      for (let portfolioPage = 1; ; portfolioPage++) {
        const batch = await api<typeof portfolios>(`/portfolios?page=${portfolioPage}`);
        portfolios.push(...batch);
        if (batch.length < 50) break;
      }
    } catch { portfoliosFailed = true; }
  }
  let selected: CustomerDetail | null = null;
  const products: Product[] = [];
  let subscriptions: Subscription[] = [];
  let subscriptionFailed = false;
  let charges: Charge[] = [];
  let historyFailed = false;
  let messages: Message[] = [];
  let messagesFailed = false;
  const messagePage = Math.max(1, Number.parseInt(params.messagePage ?? "1", 10) || 1);
  const historyPage = Math.max(1, Number.parseInt(params.historyPage ?? "1", 10) || 1);
  const historySubscription = /^[\da-f-]{36}$/i.test(params.historySubscription ?? "") ? params.historySubscription : undefined;
  const historyLink = (n: number) => `/customers?${new URLSearchParams({ customer: selected!.id, ...(historySubscription ? { historySubscription } : {}), historyPage: String(n) })}#historico`;
  if (params.customer && /^[\da-f-]{36}$/i.test(params.customer)) {
    try { selected = await api<CustomerDetail>(`/customers/${params.customer}`); } catch { /* Exibe a falha abaixo. */ }
  }
  if (selected) {
    try { messages = await api<Message[]>(`/messages?${new URLSearchParams({ customerId: selected.id, page: String(messagePage) })}`); } catch { messagesFailed = true; }
    try { charges = await api<Charge[]>(`/charges?${new URLSearchParams({ customerId: selected.id, ...(historySubscription ? { subscriptionId: historySubscription } : {}), page: String(historyPage) })}`); } catch { historyFailed = true; }
    try {
      subscriptions = await api<Subscription[]>(`/customers/${selected.id}/subscriptions`);
      for (let productPage = 1; ; productPage++) {
        const batch = await api<Product[]>(`/products?page=${productPage}`);
        products.push(...batch);
        if (batch.length < 50) break;
      }
    } catch { subscriptionFailed = true; }
  }

  return (
    <>
      <div className="page-header">
        <div>
          <p className="eyebrow">Base de contatos</p>
          <h1>Clientes</h1>
          <p className="muted">Cadastre e consulte seus clientes para emitir cobranças.</p>
        </div>
      </div>
      {canManageFinance(role) && <div style={{ marginBottom: "1.5rem" }}>{portfoliosFailed ? <p className="error" role="alert">Não foi possível carregar as carteiras para importação.</p> : <ImportForm portfolios={portfolios} />}</div>}
      {params.customer && !selected && <p className="error" role="alert">Não foi possível carregar os contatos. Selecione o cliente novamente.</p>}
      {selected && <section className="card" style={{ marginBottom: "1.5rem" }} aria-labelledby="contact-title">
        <div className="table-card-header">
          <h2 id="contact-title">Contatos — {selected.name}</h2>
          <Link className="btn btn-secondary" href="/customers">Fechar</Link>
        </div>
        {selected.collectionIneligibleReason && <p className="muted">Não cobrável: {selected.collectionIneligibleReason}</p>}
        {canOperate(role) && <LifecycleForm customer={selected} role={role} />}
        {canOperate(role) && (portfoliosFailed ? <p className="error" role="alert">Não foi possível carregar as carteiras.</p> : <CustomerForm key={selected.id} customer={selected} portfolios={portfolios} />)}
        <section aria-labelledby="subscriptions-title">
          <h2 id="subscriptions-title">Produtos contratados</h2>
          {subscriptionFailed ? <p className="error" role="alert">Não foi possível carregar os produtos contratados.</p> : <>
            {canOperate(role) && <SubscriptionForm key={selected.id} customerId={selected.id} products={products} />}
            {subscriptions.length === 0 ? <p className="muted">Nenhum produto vinculado.</p> : subscriptions.map(subscription => <article className="card" key={subscription.id}>
              <h3>{products.find(product => product.id === subscription.productId)?.name ?? "Produto"}</h3>
              <p>{subscription.endDate ? `Encerrado em ${subscription.endDate}` : "Ativo"} · {cents(subscription.priceCents)} por mês</p>
              <p>Início: {subscription.startDate} · Primeiro vencimento: {subscription.firstDueDate} · Próximo vencimento: {subscription.nextDueDate ?? "—"}</p>
              <Link href={`/customers?customer=${selected.id}&historySubscription=${subscription.id}#historico`}>Ver histórico de cobranças</Link>
              {canOperate(role) && <SubscriptionActions subscription={subscription} />}
            </article>)}
            <Link href={`/customers?customer=${selected.id}#historico`}>Ver todas as cobranças do cliente</Link>
          </>}
        </section>
        <section id="historico" aria-labelledby="history-title">
          <h2 id="history-title">Histórico de cobranças</h2>
          {historySubscription && <Link href={`/customers?customer=${selected.id}#historico`}>Mostrar todas as cobranças</Link>}
          {historyFailed ? <p className="error" role="alert">Não foi possível carregar o histórico.</p> : charges.length === 0 ? <p className="muted">Nenhuma cobrança nesta página.</p> : <ul className="settings-list">{charges.filter(charge => charge.customerId === selected!.id && (!historySubscription || charge.subscriptionId === historySubscription)).map(charge => <li key={charge.id}><span>{charge.description} · {money(charge.amount)} · Vencimento: {charge.dueDate}</span><Link href={`/charges?charge=${charge.id}#payments`}>Abrir cobrança</Link></li>)}</ul>}
          {!historyFailed && <nav className="actions" aria-label="Paginação do histórico">{historyPage > 1 && <Link className="btn btn-secondary" href={historyLink(historyPage - 1)}>Página anterior</Link>}{charges.length === 50 && <Link className="btn btn-secondary" href={historyLink(historyPage + 1)}>Próxima página</Link>}</nav>}
        </section>
        <section id="mensagens" aria-labelledby="messages-title">
          <h2 id="messages-title">Histórico de mensagens</h2>
          {messagesFailed ? <p className="error" role="alert">Não foi possível carregar as mensagens.</p> : messages.length === 0 ? <p className="muted">Nenhuma mensagem nesta página.</p> : <ul className="settings-list">{messages.map(message => <li key={message.id}><span>{message.chargeDescription ?? "Mensagem"} · {message.templateName ?? "—"} · {new Date(message.scheduledAt).toLocaleString("pt-BR")}</span><strong>{messageStatuses[message.status] ?? "Desconhecido"}</strong></li>)}</ul>}
          {!messagesFailed && <nav className="actions" aria-label="Paginação das mensagens">{messagePage > 1 && <Link className="btn btn-secondary" href={`/customers?customer=${selected.id}&messagePage=${messagePage - 1}#mensagens`}>Página anterior</Link>}{messages.length === 50 && <Link className="btn btn-secondary" href={`/customers?customer=${selected.id}&messagePage=${messagePage + 1}#mensagens`}>Próxima página</Link>}</nav>}
        </section>
        <div className="grid split" style={{ marginTop: "1.5rem" }}>
          {canOperate(role) ? <ContactForm customerId={selected.id} /> : <div />}
          <div>
            <h2>Contatos cadastrados</h2>
            {selected.contacts.length === 0 ? <p className="muted">Nenhum contato cadastrado.</p> : <ul className="settings-list">
              {selected.contacts.map(contact => <li key={contact.id}>
                <span>{contact.phone || contact.email}</span>
                {canOperate(role) && <form action={setConsent.bind(null, selected.id, contact.id, !contact.whatsAppOptIn)}>
                  <label>{contact.whatsAppOptIn ? "Motivo da revogação" : "Origem do consentimento"}<input name={contact.whatsAppOptIn ? "reason" : "source"} maxLength={200} required /></label>
                  <button className={`btn ${contact.whatsAppOptIn ? "btn-secondary" : "btn-primary"}`} type="submit">
                    {contact.whatsAppOptIn ? "Revogar WhatsApp" : "Autorizar WhatsApp"}
                  </button>
                </form>}
              </li>)}
            </ul>}
          </div>
        </div>
      </section>}
      <div className="grid split">
        {canOperate(role) ? (portfoliosFailed ? <p className="error" role="alert">Não foi possível carregar as carteiras.</p> : <CustomerForm portfolios={portfolios} />) : <p className="muted">Seu perfil permite consultar clientes.</p>}
        <section className="card table-wrap" aria-labelledby="customer-list">
          <div className="table-card-header">
            <h2 id="customer-list">Clientes cadastrados</h2>
            {!failed && <span className="pill">Página {page}</span>}
          </div>
          <form action="/customers" className="search-form">
            <label>Buscar por nome ou documento
              <input name="search" defaultValue={query} placeholder="Digite para buscar" />
            </label>
            <label className="check"><input type="checkbox" name="withoutPortfolio" value="true" defaultChecked={withoutPortfolio} /> Somente clientes sem carteira</label>
            <button className="btn btn-secondary" type="submit">Buscar</button>
          </form>
          {failed ? (
            <p className="error" role="alert">Não foi possível carregar os clientes.</p>
          ) : customers.length === 0 ? (
            <p className="empty"><strong>Nenhum cliente cadastrado</strong>Cadastre um cliente ao lado para começar a emitir cobranças.</p>
          ) : (
            <table>
              <thead><tr><th>Nome</th><th>Documento</th><th>Carteira</th><th>Situação de cobrança</th><th>Cadastro</th><th>Ações</th></tr></thead>
              <tbody>{customers.map(customer =>
                  <tr key={customer.id}><td data-label="Nome">{customer.name}</td><td data-label="Documento">{customer.document || "—"}</td><td data-label="Carteira">{customer.portfolioId ? portfolios.find(portfolio => portfolio.id === customer.portfolioId)?.name ?? "—" : "Sem carteira"}</td><td data-label="Situação de cobrança">{customer.collectionIneligibleReason ? `Não cobrável: ${customer.collectionIneligibleReason}` : "—"}</td><td data-label="Cadastro">{new Date(customer.createdAt).toLocaleDateString("pt-BR")}</td><td data-label="Ações"><div className="actions"><Link className="btn btn-secondary" href={`/customers?customer=${customer.id}`}>Ver contatos</Link>{isAdmin(role) && <a className="btn btn-secondary" href={`/api/customers/${customer.id}/export`}>Exportar</a>}</div></td></tr>
              )}</tbody>
            </table>
          )}
          {!failed && <nav className="actions" aria-label="Paginação de clientes">
            {page > 1 && <Link className="btn btn-secondary" href={pageLink(page - 1)}>Página anterior</Link>}
            {customers.length === 50 && <Link className="btn btn-secondary" href={pageLink(page + 1)}>Próxima página</Link>}
          </nav>}
        </section>
      </div>
    </>
  );
}
