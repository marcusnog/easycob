// Papéis devolvidos por /tenant/me como texto (grupos do Cognito). Espelham as políticas RequireRole da API;
// a API continua sendo a barreira real (403), aqui só decidimos o que exibir.
export const roles = ["Owner", "Admin", "Finance", "Collector", "Viewer"] as const;
export type Role = (typeof roles)[number];

/** Normaliza o papel recebido da API; ausente ou desconhecido vira "Viewer" (menor privilégio). */
export function toRole(value: unknown): Role {
  return roles.find(role => role === value) ?? "Viewer";
}

/** Owner/Admin: templates, régua, reconciliação, auditoria, configurações, exportação e anonimização. */
export const isAdmin = (role: Role) => role === "Owner" || role === "Admin";

/** POST /messages/{id}/retry: Owner, Admin e Collector. */
export const canRetryMessages = (role: Role) => isAdmin(role) || role === "Collector";

/** Envio manual (MSG-021) e cadastro/edição de clientes e contatos: Owner, Admin, Finance e Collector. */
export const canOperate = (role: Role) => role !== "Viewer";

/** Envio em lote (MSG-026) e importação de clientes: Owner, Admin e Finance. */
export const canManageFinance = (role: Role) => isAdmin(role) || role === "Finance";
