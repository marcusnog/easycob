using System.Globalization;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Messaging;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Core.Composition;

/// <summary>
/// Dados de uma cobrança para personalizar mensagens de WhatsApp. Fica fora de <c>Modules.*</c>
/// porque compõe Billing, Customers, Tenancy e Messaging.
/// </summary>
/// <param name="IneligibleReason">Motivo (MSG-019) da cobrança/parcela/cliente não poder ser cobrado, ou null.</param>
/// <param name="Values">Valores já formatados por campo de <see cref="TemplateFields.All"/>.</param>
/// <param name="InstallmentId">Parcela usada nos campos <c>parcela.*</c> (null quando a cobrança não tem parcelas).</param>
public sealed record ChargeMessageContext(string? IneligibleReason, IReadOnlyDictionary<string, string> Values, Guid? InstallmentId)
{
    /// <summary>Cliente da cobrança, para conferir opt-in/opt-out do contato destinatário.</summary>
    public Guid CustomerId { get; init; }

    /// <summary>
    /// Carrega o contexto ignorando os filtros globais (o worker não tem tenant resolvido) e restringindo
    /// explicitamente a <paramref name="tenantId"/>. Retorna null quando a cobrança, o cliente, o tenant ou a
    /// parcela informada não existem nesse tenant. <paramref name="installmentId"/> nulo seleciona a parcela em
    /// aberto de vencimento mais antigo.
    /// </summary>
    public static async Task<ChargeMessageContext?> LoadAsync(
        EasyCobDbContext db, Guid tenantId, Guid chargeId, Guid? installmentId, DateOnly today, CancellationToken ct)
    {
        var charge = await db.Charges.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == chargeId, ct);
        if (charge is null) return null;
        var customer = await db.Customers.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == charge.CustomerId, ct);
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tenantId, ct);
        if (customer is null || tenant is null) return null;

        var installments = await db.Installments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ChargeId == chargeId)
            .OrderBy(x => x.Number)
            .ToListAsync(ct);
        var payments = await db.Payments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ChargeId == chargeId)
            .Select(x => x.Amount)
            .ToListAsync(ct);
        var totalPaid = payments.Sum();
        var amounts = installments.Select(x => x.Amount).ToArray();

        Installment? installment;
        if (installmentId is { } id)
        {
            installment = installments.SingleOrDefault(x => x.Id == id);
            if (installment is null) return null;
        }
        else
        {
            installment = installments.FirstOrDefault(x => !InstallmentSchedule.IsSettled(amounts, x.Number, totalPaid));
        }

        string? reason = null;
        if (charge.Status == ChargeStatus.Cancelled) reason = "charge-cancelled";
        else if (charge.Status == ChargeStatus.Paid) reason = "charge-paid";
        else if (installments.Count != 0
            && (installment is null || InstallmentSchedule.IsSettled(amounts, installment.Number, totalPaid)))
            reason = "installment-paid";
        else if (customer.ArchivedAt is not null) reason = "customer-archived";
        else if (customer.PortfolioId is null) reason = "no-portfolio";
        else if (customer.PortfolioId is not null && !await db.Portfolios.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenantId && x.Id == customer.PortfolioId && x.Active, ct)) reason = "portfolio-inactive";

        // Cobrança sem parcelas (legado): os campos de parcela refletem a própria cobrança como parcela única.
        var number = installment?.Number ?? 1;
        var total = installments.Count == 0 ? 1 : installments.Count;
        var amount = installment?.Amount ?? charge.Amount;
        var dueDate = installment?.DueDate ?? charge.DueDate;
        var daysOverdue = Math.Max(0, today.DayNumber - dueDate.DayNumber);

        var values = new Dictionary<string, string>
        {
            ["cliente.nome"] = customer.Name,
            ["empresa.nome"] = tenant.Name,
            ["cobranca.descricao"] = charge.Description,
            ["cobranca.saldo"] = TemplateRenderer.Money(charge.Amount - totalPaid, tenant.Currency),
            ["parcela.numero"] = $"{number}/{total}",
            ["parcela.valor"] = TemplateRenderer.Money(amount, tenant.Currency),
            ["parcela.vencimento"] = TemplateRenderer.Date(dueDate),
            ["parcela.dias_atraso"] = daysOverdue.ToString(CultureInfo.InvariantCulture)
        };
        return new ChargeMessageContext(reason, values, installment?.Id) { CustomerId = customer.Id };
    }
}
