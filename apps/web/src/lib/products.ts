export type Product = { id: string; name: string; description: string | null; defaultPriceCents: number; active: boolean; periodicity: "monthly" };
export type Subscription = { id: string; customerId: string; productId: string; priceCents: number; startDate: string; firstDueDate: string; referenceDay: number; endDate: string | null; nextDueDate: string | null };
export type MonthlyCharge = { id: string | null; competence: string; priceCents: number; dueDate: string };

export function cents(value: number) {
  return new Intl.NumberFormat("pt-BR", { style: "currency", currency: "BRL" }).format(value / 100);
}
