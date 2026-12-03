using EasyCob.Core.Data;
using EasyCob.Core.Modules.Customers;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Core.Composition;

/// <summary>Resolve o telefone de WhatsApp de um cliente respeitando opt-in e opt-out dos contatos.</summary>
public static class MessageRecipient
{
    /// <summary>
    /// Retorna o telefone do primeiro contato do cliente com opt-in, telefone e sem opt-out. Sem destinatário,
    /// <c>IneligibleReason</c> é <c>opt-out</c> quando algum contato revogou o consentimento, senão <c>no-opt-in</c>.
    /// Restringe explicitamente a <paramref name="tenantId"/> (ignora os filtros globais, como o worker).
    /// </summary>
    public static async Task<(string? Phone, string? IneligibleReason)> ResolveAsync(
        EasyCobDbContext db, Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var customer = await db.Customers.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == customerId, ct);
        if (customer is not null && customer.PortfolioId is null) return (null, "no-portfolio");
        if (customer?.PortfolioId is not null && !await db.Portfolios.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenantId && x.Id == customer.PortfolioId && x.Active, ct))
            return (null, "portfolio-inactive");
        var contacts = await db.Contacts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        if (contacts.Any(x => x.OptOutAt != null)) return (null, "opt-out");
        var eligible = contacts.FirstOrDefault(x => x.WhatsAppOptIn && PhoneRules.Normalize(x.Phone) != null && x.OptOutAt == null);
        if (eligible is not null) return (PhoneRules.Normalize(eligible.Phone)!.TrimStart('+'), null);
        return (null, "no-opt-in");
    }
}
