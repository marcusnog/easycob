import Link from "next/link";
import { api, currentRole } from "@/lib/api";
import { canManageFinance } from "@/lib/roles";
import { cents, type Product } from "@/lib/products";
import ProductForm from "./product-form";

export default async function ProductsPage({ searchParams }: { searchParams: Promise<{ page?: string; edit?: string }> }) {
  const params = await searchParams;
  const page = Math.max(1, Number.parseInt(params.page ?? "1", 10) || 1);
  const role = await currentRole();
  let products: Product[] = [];
  let selected: Product | undefined;
  let failed = false;
  try {
    products = await api<Product[]>(`/products?page=${page}`);
    if (params.edit && /^[\da-f-]{36}$/i.test(params.edit)) selected = await api<Product>(`/products/${params.edit}`);
  } catch { failed = true; }
  return <>
    <div className="page-header"><div><p className="eyebrow">Serviços</p><h1>Catálogo</h1><p className="muted">Produtos mensais e seus preços de referência.</p></div></div>
    <div className="grid split">
      {canManageFinance(role) ? (params.edit && !selected ? <p className="error" role="alert">Não foi possível carregar o produto para edição.</p> : <ProductForm key={selected?.id ?? "new"} product={selected} />) : <p className="muted">Seu perfil permite consultar o catálogo.</p>}
      <section className="card table-wrap" aria-labelledby="products-title"><h2 id="products-title">Produtos</h2>
        {failed ? <p className="error" role="alert">Não foi possível carregar o catálogo.</p> : products.length === 0 ? <p className="empty">Nenhum produto nesta página.</p> : <table><thead><tr><th>Produto</th><th>Preço</th><th>Periodicidade</th><th>Situação</th><th>Ações</th></tr></thead><tbody>{products.map(product => <tr key={product.id}><td data-label="Produto">{product.name}</td><td data-label="Preço">{cents(product.defaultPriceCents)}</td><td data-label="Periodicidade">Mensal</td><td data-label="Situação">{product.active ? "Ativo" : "Inativo"}</td><td data-label="Ações">{canManageFinance(role) && <Link href={`/products?page=${page}&edit=${product.id}`} className="btn btn-secondary">Editar</Link>}</td></tr>)}</tbody></table>}
        {!failed && <nav className="actions" aria-label="Paginação de produtos">{page > 1 && <Link className="btn btn-secondary" href={`/products?page=${page - 1}`}>Página anterior</Link>}{products.length === 50 && <Link className="btn btn-secondary" href={`/products?page=${page + 1}`}>Próxima página</Link>}</nav>}
      </section>
    </div>
  </>;
}
