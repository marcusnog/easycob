import Link from "next/link";
import { api, currentRole, money } from "@/lib/api";
import { canManageFinance, isAdmin } from "@/lib/roles";
import ProductForm, { ArchiveButton } from "./products-form";

type Product = { id: string; name: string; description?: string | null; unitPrice: number; createdAt: string };

export default async function ProductsPage({ searchParams }: { searchParams: Promise<{ edit?: string }> }) {
  const params = await searchParams;
  let products: Product[] = [];
  let failed = false;
  const role = await currentRole();
  try { products = await api<Product[]>("/products"); } catch { failed = true; }
  const editing = products.find(product => product.id === params.edit);
  const canWrite = canManageFinance(role);

  return (
    <>
      <div className="page-header">
        <div>
          <p className="eyebrow">Catálogo</p>
          <h1>Produtos</h1>
          <p className="muted">Cadastre os produtos e serviços usados nas assinaturas.</p>
        </div>
      </div>
      <div className="grid split">
        {canWrite ? <div className="card"><ProductForm product={editing} /></div> : <div />}
        <section className="card table-wrap" aria-labelledby="product-list">
          <div className="table-card-header">
            <h2 id="product-list">Produtos cadastrados</h2>
            {!failed && <span className="pill">{products.length} ativo{products.length === 1 ? "" : "s"}</span>}
          </div>
          {failed ? (
            <p className="error" role="alert">Não foi possível carregar os produtos.</p>
          ) : products.length === 0 ? (
            <p className="empty"><strong>Nenhum produto cadastrado</strong>Cadastre um produto para criar assinaturas.</p>
          ) : (
            <table>
              <thead><tr><th>Nome</th><th>Preço</th><th>Situação</th>{canWrite && <th>Ações</th>}</tr></thead>
              <tbody>{products.map(product => (
                <tr key={product.id}>
                  <td data-label="Nome">{product.name}</td>
                  <td data-label="Preço">{money(product.unitPrice)}</td>
                  <td data-label="Situação"><span className="pill ok">Ativo</span></td>
                  {canWrite && <td data-label="Ações"><div className="actions">
                    <Link className="btn btn-secondary" href={`/products?edit=${product.id}`} aria-label={`Editar ${product.name}`}>Editar</Link>
                    {/* A API só aceita Owner/Admin em DELETE /products/{id}. */}
                    {isAdmin(role) && <ArchiveButton id={product.id} name={product.name} />}
                  </div></td>}
                </tr>
              ))}</tbody>
            </table>
          )}
        </section>
      </div>
    </>
  );
}
