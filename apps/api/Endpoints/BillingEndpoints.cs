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
        group.MapGet("/", async (ChargeStatus? status, int? page, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = db.Charges.AsQueryable();
            if (status.HasValue) query = query.Where(x => x.Status == status);
            return await query.OrderBy(x => x.DueDate).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new { x.Id, x.CustomerId, x.Description, x.Amount, x.DueDate, x.Status }).ToListAsync(ct);
        });

        group.MapGet("/{id:guid}", async (Guid id, EasyCobDbContext db, CancellationToken ct) =>
        {
            var charge = await db.Charges.Where(x => x.Id == id).Select(x => new
            {
                x.Id,
                x.CustomerId,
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
            if (!await db.Customers.AnyAsync(x => x.Id == request.CustomerId && x.ArchivedAt == null, ct)) errors["customerId"] = ["Cliente não encontrado."];
            if (errors.Count != 0) return Results.ValidationProblem(errors);

            var charge = await ChargeIssuer.StageAsync(db, tenant.TenantId,
                new ChargeDraft(request.CustomerId, request.Description, roundedAmount, request.FirstDueDate, request.Installments),
                DateTimeOffset.UtcNow, ct);
            db.Audit(http.User, "charge.created", nameof(Charge), charge.Id);
            await db.SaveChangesAsync(ct);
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

        MapProducts(app);
        MapSubscriptions(app);
    }

    private static void MapProducts(WebApplication app)
    {
        var products = app.MapGroup("/products").RequireAuthorization();

        products.MapGet("/", async (string? search, int? page, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = db.Products.Where(x => x.ArchivedAt == null);
            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(x => EF.Functions.ILike(x.Name, $"%{search.Trim()}%"));
            return await query.OrderBy(x => x.Name).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new { x.Id, x.Name, x.Description, x.UnitPrice, x.CreatedAt }).ToListAsync(ct);
        });

        products.MapGet("/{id:guid}", async (Guid id, EasyCobDbContext db, CancellationToken ct) =>
        {
            var product = await db.Products.Where(x => x.Id == id && x.ArchivedAt == null)
                .Select(x => new { x.Id, x.Name, x.Description, x.UnitPrice, x.CreatedAt }).SingleOrDefaultAsync(ct);
            return product is null ? Results.NotFound() : Results.Ok(product);
        });

        products.MapPost("/", async (ProductRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var errors = ValidateProduct(request, out var unitPrice);
            if (errors.Count != 0) return Results.ValidationProblem(errors);

            var product = new Product { Name = request.Name.Trim(), Description = EmptyToNull(request.Description), UnitPrice = unitPrice };
            db.Products.Add(product);
            db.Audit(http.User, "product.created", nameof(Product), product.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/products/{product.Id}", new { product.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));

        products.MapPut("/{id:guid}", async (Guid id, ProductRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var errors = ValidateProduct(request, out var unitPrice);
            if (errors.Count != 0) return Results.ValidationProblem(errors);
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == id && x.ArchivedAt == null, ct);
            if (product is null) return Results.NotFound();

            product.Name = request.Name.Trim();
            product.Description = EmptyToNull(request.Description);
            product.UnitPrice = unitPrice;
            db.Audit(http.User, "product.updated", nameof(Product), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));

        products.MapDelete("/{id:guid}", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == id && x.ArchivedAt == null, ct);
            if (product is null) return Results.NotFound();
            product.ArchivedAt = DateTimeOffset.UtcNow;
            db.Audit(http.User, "product.archived", nameof(Product), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
    }

    private static void MapSubscriptions(WebApplication app)
    {
        var subscriptions = app.MapGroup("/subscriptions").RequireAuthorization();
        var writers = new[] { "Owner", "Admin", "Finance" };

        subscriptions.MapGet("/", async (Guid? customerId, SubscriptionStatus? status, int? page, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = db.Subscriptions.AsQueryable();
            if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId);
            if (status.HasValue) query = query.Where(x => x.Status == status);
            return await query.OrderBy(x => x.NextDueDate).ThenBy(x => x.Id).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new { x.Id, x.CustomerId, x.ProductId, x.Description, x.Amount, x.DayOfMonth, x.NextDueDate, x.EndDate, x.Status, x.CreatedAt, x.CancelledAt })
                .ToListAsync(ct);
        });

        subscriptions.MapGet("/{id:guid}", async (Guid id, EasyCobDbContext db, CancellationToken ct) =>
        {
            var subscription = await db.Subscriptions.Where(x => x.Id == id)
                .Select(x => new { x.Id, x.CustomerId, x.ProductId, x.Description, x.Amount, x.DayOfMonth, x.NextDueDate, x.EndDate, x.Status, x.CreatedAt, x.CancelledAt })
                .SingleOrDefaultAsync(ct);
            return subscription is null ? Results.NotFound() : Results.Ok(subscription);
        });

        subscriptions.MapPost("/", async (SubscriptionRequest request, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var today = await TenantTodayAsync(db, tenant, ct);
            decimal? amount = null;
            if (request.Amount is { } requested)
            {
                amount = decimal.Round(requested, 2, MidpointRounding.AwayFromZero);
                if (amount <= 0) errors["amount"] = ["Valor deve ser pelo menos 0,01."];
            }
            if (request.DayOfMonth is < 1 or > 31) errors["dayOfMonth"] = ["Dia do vencimento deve estar entre 1 e 31."];
            if (request.StartDate < today) errors["startDate"] = ["Data de início não pode estar no passado."];
            else if (!errors.ContainsKey("dayOfMonth") && request.StartDate.Day != request.DayOfMonth)
                errors["startDate"] = ["Data de início deve cair no dia do vencimento."];
            if (request.EndDate is { } endDate && endDate < request.StartDate) errors["endDate"] = ["Data de término deve ser igual ou posterior ao início."];
            if (!await db.Customers.AnyAsync(x => x.Id == request.CustomerId && x.ArchivedAt == null, ct)) errors["customerId"] = ["Cliente não encontrado."];
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == request.ProductId && x.ArchivedAt == null, ct);
            if (product is null) errors["productId"] = ["Produto não encontrado."];
            if (errors.Count != 0) return Results.ValidationProblem(errors);

            var subscription = new Subscription
            {
                CustomerId = request.CustomerId,
                ProductId = product!.Id,
                Description = product.Name,
                Amount = amount ?? product.UnitPrice,
                DayOfMonth = request.DayOfMonth,
                NextDueDate = request.StartDate,
                EndDate = request.EndDate,
                Status = SubscriptionStatus.Active
            };
            db.Subscriptions.Add(subscription);
            db.Audit(http.User, "subscription.created", nameof(Subscription), subscription.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/subscriptions/{subscription.Id}", new { subscription.Id });
        }).RequireAuthorization(policy => policy.RequireRole(writers));

        // Alterar valor ou dia vale apenas para ciclos futuros: NextDueDate corrente e cobranças já emitidas não mudam.
        subscriptions.MapPut("/{id:guid}", async (Guid id, SubscriptionUpdateRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var amount = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) errors["amount"] = ["Valor deve ser pelo menos 0,01."];
            if (request.DayOfMonth is < 1 or > 31) errors["dayOfMonth"] = ["Dia do vencimento deve estar entre 1 e 31."];
            if (errors.Count != 0) return Results.ValidationProblem(errors);
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (subscription.Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Finished)
                return Results.Conflict(new { error = "Assinatura encerrada não pode ser alterada." });

            subscription.Amount = amount;
            subscription.DayOfMonth = request.DayOfMonth;
            db.Audit(http.User, "subscription.updated", nameof(Subscription), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(writers));

        subscriptions.MapPost("/{id:guid}/pause", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (subscription.Status != SubscriptionStatus.Active) return Results.Conflict(new { error = "Somente assinatura ativa pode ser pausada." });

            subscription.Status = SubscriptionStatus.Paused;
            db.Audit(http.User, "subscription.paused", nameof(Subscription), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(writers));

        subscriptions.MapPost("/{id:guid}/resume", async (Guid id, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (subscription.Status != SubscriptionStatus.Paused) return Results.Conflict(new { error = "Somente assinatura pausada pode ser retomada." });

            // Ciclos vencidos durante a pausa não são cobrados: retoma no primeiro vencimento a partir de hoje.
            var today = await TenantTodayAsync(db, tenant, ct);
            var next = subscription.NextDueDate;
            while (next < today) next = SubscriptionCycle.Next(next, subscription.DayOfMonth);
            subscription.NextDueDate = next;
            // Sem vencimento restante dentro do período da assinatura: encerra, como o worker faria.
            subscription.Status = subscription.EndDate is { } endDate && next > endDate ? SubscriptionStatus.Finished : SubscriptionStatus.Active;
            db.Audit(http.User, "subscription.resumed", nameof(Subscription), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(writers));

        subscriptions.MapPost("/{id:guid}/cancel", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (subscription.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Paused))
                return Results.Conflict(new { error = "Assinatura já encerrada." });

            subscription.Status = SubscriptionStatus.Cancelled;
            subscription.CancelledAt = DateTimeOffset.UtcNow;
            db.Audit(http.User, "subscription.cancelled", nameof(Subscription), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(writers));
    }

    // Data civil do tenant: Tenant.TimeZone, como no worker de assinaturas.
    private static async Task<DateOnly> TenantTodayAsync(EasyCobDbContext db, EasyCob.Core.Tenancy.TenantContext tenant, CancellationToken ct)
    {
        var timeZone = await db.Tenants.Where(x => x.Id == tenant.TenantId).Select(x => x.TimeZone).SingleAsync(ct);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime);
    }

    // Os limites de tamanho são a única barreira: a coluna é text e o banco não os impõe.
    private static Dictionary<string, string[]> ValidateProduct(ProductRequest request, out decimal unitPrice)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name)) errors["name"] = ["Nome é obrigatório."];
        else if (name.Length > 120) errors["name"] = ["Nome deve ter no máximo 120 caracteres."];
        if (request.Description is { } description && description.Trim().Length > 500)
            errors["description"] = ["Descrição deve ter no máximo 500 caracteres."];
        unitPrice = decimal.Round(request.UnitPrice, 2, MidpointRounding.AwayFromZero);
        if (unitPrice <= 0) errors["unitPrice"] = ["Preço deve ser pelo menos 0,01."];
        return errors;
    }

    private static void AddEvent(EasyCobDbContext db, string type, object payload) =>
        db.OutboxMessages.Add(new OutboxMessage { Type = type, Payload = JsonSerializer.Serialize(payload) });
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}

internal sealed record CreateChargeRequest(Guid CustomerId, string Description, decimal Amount, DateOnly FirstDueDate, int Installments = 1);
internal sealed record ProductRequest(string Name, string? Description, decimal UnitPrice);
internal sealed record SubscriptionRequest(Guid CustomerId, Guid ProductId, decimal? Amount, int DayOfMonth, DateOnly StartDate, DateOnly? EndDate);
internal sealed record SubscriptionUpdateRequest(decimal Amount, int DayOfMonth);
internal sealed record PaymentRequest(decimal Amount, string? ExternalId);
