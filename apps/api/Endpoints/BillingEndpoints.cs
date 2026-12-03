using System.Text.Json;
using EasyCob.Core.Composition;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Audit;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Messaging;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Api.Endpoints;

internal static class BillingEndpoints
{
    public static void MapBilling(this WebApplication app)
    {
        var group = app.MapGroup("/charges").RequireAuthorization();
        group.MapGet("/", async (ChargeStatus? status, Guid? customerId, Guid? subscriptionId, int? page, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = db.Charges.AsQueryable();
            if (http.User.IsInRole("Collector")) { var customers = PortfolioEndpoints.VisibleCustomers(http, db); query = query.Where(x => customers.Any(c => c.Id == x.CustomerId)); }
            if (status.HasValue) query = query.Where(x => x.Status == status);
            if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId);
            if (subscriptionId.HasValue) query = query.Where(x => x.SubscriptionId == subscriptionId);
            return await query.OrderBy(x => x.DueDate).ThenBy(x => x.Id).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new { x.Id, x.CustomerId, x.SubscriptionId, x.Description, x.Amount, x.DueDate, x.Status }).ToListAsync(ct);
        });

        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var customers = PortfolioEndpoints.VisibleCustomers(http, db);
            var charge = await db.Charges.Where(x => x.Id == id && customers.Any(c => c.Id == x.CustomerId)).Select(x => new
            {
                x.Id,
                x.CustomerId,
                x.SubscriptionId,
                x.Competence,
                x.Description,
                x.Amount,
                x.DueDate,
                x.Status,
                Installments = db.Installments.Where(i => i.ChargeId == x.Id).OrderBy(i => i.Number).ToArray(),
                Payments = db.Payments.Where(p => p.ChargeId == x.Id).OrderBy(p => p.PaidAt).ToArray()
            }).SingleOrDefaultAsync(ct);
            return charge is null ? Results.NotFound() : Results.Ok(charge);
        });

        group.MapPost("/", async (CreateChargeRequest request, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var roundedAmount = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
            if (string.IsNullOrWhiteSpace(request.Description)) errors["description"] = ["Descrição é obrigatória."];
            if (roundedAmount <= 0) errors["amount"] = ["Valor deve ser pelo menos 0,01."];
            if (request.Installments is < 1 or > 120) errors["installments"] = ["Quantidade deve estar entre 1 e 120."];
            if (!await PortfolioEndpoints.ManagedCustomers(http, db).AnyAsync(x => x.Id == request.CustomerId && x.ArchivedAt == null, ct)) errors["customerId"] = ["Cliente não encontrado."];
            if (errors.Count != 0) return Results.ValidationProblem(errors);

            var charge = new Charge
            {
                CustomerId = request.CustomerId,
                Description = request.Description.Trim(),
                Amount = roundedAmount,
                DueDate = request.FirstDueDate
            };
            await PersistChargeAsync(charge, request.Installments, http, tenant, db, ct);
            return Results.Created($"/charges/{charge.Id}", new { charge.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        group.MapPost("/{id:guid}/payments", async (Guid id, PaymentRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var amount = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) return Invalid("amount", "Valor deve ser pelo menos 0,01.");
            var charge = await db.Charges.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (charge is null) return Results.NotFound();
            if (charge.Status == ChargeStatus.Cancelled) return Results.Conflict(new { error = "Cobrança cancelada." });
            if (!string.IsNullOrWhiteSpace(request.ExternalId) && await db.Payments.AnyAsync(x => x.ExternalId == request.ExternalId, ct))
                return Results.Conflict(new { error = "Pagamento já registrado." });
            var paid = await db.Payments.Where(x => x.ChargeId == id).SumAsync(x => x.Amount, ct);
            if (paid + amount > charge.Amount) return Invalid("amount", "Pagamento excede o saldo da cobrança.");

            var payment = new Payment { ChargeId = id, Amount = amount, PaidAt = DateTimeOffset.UtcNow, ExternalId = EmptyToNull(request.ExternalId) };
            db.Payments.Add(payment);
            charge.RecordPayment(paid, amount);
            AddEvent(db, "billing.payment-recorded.v1", new { payment.Id, ChargeId = id, payment.Amount, payment.PaidAt });
            db.Audit(http.User, "payment.recorded", nameof(Payment), payment.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/charges/{id}/payments/{payment.Id}", new { payment.Id, charge.Status });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));

        group.MapPost("/{id:guid}/cancel", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var charge = await db.Charges.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (charge is null) return Results.NotFound();
            var hasPayments = await db.Payments.AnyAsync(x => x.ChargeId == id, ct);
            if (hasPayments) return Results.Conflict(new { error = "Cobrança com pagamento não pode ser cancelada." });
            charge.Cancel(hasPayments);
            AddEvent(db, "billing.charge-cancelled.v1", new { charge.Id });
            db.Audit(http.User, "charge.cancelled", nameof(Charge), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));
    }

    internal static async Task PersistChargeAsync(Charge charge, int installmentCount, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct)
    {
        db.Charges.Add(charge);
        var installments = InstallmentSchedule.Create(charge.Id, charge.Amount, installmentCount, charge.DueDate);
        db.Installments.AddRange(installments);
        // Mesmo destinatário do envio manual: contato com opt-in, telefone e sem opt-out, em ordem estável.
        var (phone, _) = await MessageRecipient.ResolveAsync(db, tenant.TenantId, charge.CustomerId, ct);
        if (phone is not null)
        {
            var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.CustomerId == charge.CustomerId, ct);
            if (conversation is null)
            {
                conversation = new Conversation { CustomerId = charge.CustomerId, LastMessageAt = DateTimeOffset.UtcNow };
                db.Conversations.Add(conversation);
            }
            var rules = await db.CollectionRules.Where(x => x.Active).ToListAsync(ct);
            var timeZoneId = await db.Tenants.Where(x => x.Id == tenant.TenantId).Select(x => x.TimeZone).SingleAsync(ct);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            var now = DateTimeOffset.UtcNow;
            foreach (var installment in installments)
            {
                foreach (var rule in rules)
                {
                    var scheduledAt = CollectionSchedule.ScheduledAt(installment.DueDate, rule.DaysOffset, zone);
                    if (scheduledAt <= now) continue;
                    db.Messages.Add(new Message
                    {
                        ConversationId = conversation.Id,
                        ChargeId = charge.Id,
                        InstallmentId = installment.Id,
                        CollectionRuleId = rule.Id,
                        Origin = MessageOrigin.Rule,
                        MessageTemplateId = rule.MessageTemplateId,
                        Recipient = phone,
                        ScheduledAt = scheduledAt
                    });
                }
            }
        }
        AddEvent(db, "billing.charge-created.v1", new { charge.Id, charge.CustomerId, charge.Amount, charge.DueDate });
        db.Audit(http.User, "charge.created", nameof(Charge), charge.Id);
        await db.SaveChangesAsync(ct);
    }

    private static void AddEvent(EasyCobDbContext db, string type, object payload) =>
        db.OutboxMessages.Add(new OutboxMessage { Type = type, Payload = JsonSerializer.Serialize(payload) });
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}

internal sealed record CreateChargeRequest(Guid CustomerId, string Description, decimal Amount, DateOnly FirstDueDate, int Installments = 1);
internal sealed record PaymentRequest(decimal Amount, string? ExternalId);
