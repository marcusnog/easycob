using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Api.Endpoints;

internal static class SubscriptionEndpoints
{
    public static void MapSubscriptions(this WebApplication app)
    {
        var products = app.MapGroup("/products").RequireAuthorization();
        products.MapGet("/", async (int? page, EasyCobDbContext db, CancellationToken ct) =>
            await db.Products.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new { x.Id, x.Name, x.Description, x.DefaultPriceCents, x.Active, Periodicity = "monthly" }).ToListAsync(ct));
        products.MapGet("/{id:guid}", async (Guid id, EasyCobDbContext db, CancellationToken ct) =>
        {
            var x = await db.Products.SingleOrDefaultAsync(x => x.Id == id, ct);
            return x is null ? Results.NotFound() : Results.Ok(new { x.Id, x.Name, x.Description, x.DefaultPriceCents, x.Active, Periodicity = "monthly" });
        });
        products.MapPost("/", async (ProductRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (!Valid(request)) return Invalid("product", "Informe nome, preço positivo em centavos e periodicidade monthly.");
            var product = new Product { Name = request.Name.Trim(), Description = request.Description?.Trim(), DefaultPriceCents = request.DefaultPriceCents, Active = request.Active };
            db.Products.Add(product);
            db.Audit(http.User, "product.created", nameof(Product), product.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/products/{product.Id}", new { product.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));
        products.MapPut("/{id:guid}", async (Guid id, ProductRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (!Valid(request)) return Invalid("product", "Informe nome, preço positivo em centavos e periodicidade monthly.");
            await Lock(db, tenant.TenantId, $"product:{id}", ct);
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (product is null) return Results.NotFound();
            product.Name = request.Name.Trim(); product.Description = request.Description?.Trim(); product.DefaultPriceCents = request.DefaultPriceCents; product.Active = request.Active;
            db.Audit(http.User, "product.updated", nameof(Product), product.Id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));

        var customers = app.MapGroup("/customers/{customerId:guid}/subscriptions").RequireAuthorization();
        customers.MapGet("/", async (Guid customerId, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (!await PortfolioEndpoints.VisibleCustomers(http, db).AnyAsync(x => x.Id == customerId && x.ArchivedAt == null, ct)) return Results.NotFound();
            var zone = TimeZoneInfo.FindSystemTimeZoneById(await db.Tenants.Where(x => x.Id == tenant.TenantId).Select(x => x.TimeZone).SingleAsync(ct));
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
            var subscriptions = await db.Subscriptions.Where(x => x.CustomerId == customerId).OrderBy(x => x.StartDate).ToListAsync(ct);
            var charges = await db.Charges.Where(x => x.CustomerId == customerId && x.SubscriptionId != null).Select(x => new { x.SubscriptionId, x.Competence }).ToListAsync(ct);
            return Results.Ok(subscriptions.Select(x => new { x.Id, x.CustomerId, x.ProductId, x.PriceCents, x.StartDate, x.FirstDueDate, x.ReferenceDay, x.EndDate, NextDueDate = NextDueDate(x, today, charges.Where(c => c.SubscriptionId == x.Id).Select(c => c.Competence).ToHashSet()) }));
        });
        customers.MapPost("/", async (Guid customerId, SubscriptionRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (request.PriceCents is <= 0 or > 999999999999999999 || request.ReferenceDay is < 1 or > 31 || request.StartDate == default || request.FirstDueDate < request.StartDate || request.FirstDueDate.Day != Math.Min(request.ReferenceDay, DateTime.DaysInMonth(request.FirstDueDate.Year, request.FirstDueDate.Month)))
                return Invalid("subscription", "Confira preço, início, primeiro vencimento e dia de referência.");
            if (!await PortfolioEndpoints.ManagedCustomers(http, db).AnyAsync(x => x.Id == customerId && x.ArchivedAt == null, ct)) return Results.NotFound();
            await Lock(db, tenant.TenantId, $"product:{request.ProductId}", ct);
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == request.ProductId, ct);
            if (product is null) return Results.NotFound();
            if (!product.Active) return Results.Conflict(new { error = "Produto inativo." });
            var subscription = new Subscription { CustomerId = customerId, ProductId = product.Id, PriceCents = request.PriceCents, StartDate = request.StartDate, FirstDueDate = request.FirstDueDate, ReferenceDay = request.ReferenceDay };
            db.Subscriptions.Add(subscription);
            db.Audit(http.User, "subscription.created", nameof(Subscription), subscription.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/subscriptions/{subscription.Id}", new { subscription.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        var subscriptionsGroup = app.MapGroup("/subscriptions/{id:guid}").RequireAuthorization();
        subscriptionsGroup.MapGet("/", async (Guid id, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (!await PortfolioEndpoints.VisibleCustomers(http, db).AnyAsync(x => x.Id == subscription.CustomerId, ct)) return Results.NotFound();
            var zone = TimeZoneInfo.FindSystemTimeZoneById(await db.Tenants.Where(x => x.Id == tenant.TenantId).Select(x => x.TimeZone).SingleAsync(ct));
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
            var emitted = (await db.Charges.Where(x => x.SubscriptionId == id).Select(x => x.Competence).ToListAsync(ct)).ToHashSet();
            return Results.Ok(new { subscription.Id, subscription.CustomerId, subscription.ProductId, subscription.PriceCents, subscription.StartDate, subscription.FirstDueDate, subscription.ReferenceDay, subscription.EndDate, NextDueDate = NextDueDate(subscription, today, emitted) });
        });
        subscriptionsGroup.MapPost("/end", async (Guid id, EndSubscriptionRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            await Lock(db, tenant.TenantId, $"subscription:{id}", ct);
            var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (subscription is null) return Results.NotFound();
            if (!await PortfolioEndpoints.ManagedCustomers(http, db).AnyAsync(x => x.Id == subscription.CustomerId, ct)) return Results.NotFound();
            if (request.EffectiveDate < subscription.StartDate) return Invalid("effectiveDate", "Data anterior ao início.");
            if (subscription.EndDate is not null && subscription.EndDate != request.EffectiveDate) return Results.Conflict(new { error = "Vínculo já encerrado." });
            subscription.EndDate = request.EffectiveDate;
            db.Audit(http.User, "subscription.ended", nameof(Subscription), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));
        subscriptionsGroup.MapPost("/monthly-charges/preview", (Guid id, CompetenceRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) => Monthly(id, request, false, http, tenant, db, ct));
        subscriptionsGroup.MapPost("/monthly-charges", (Guid id, CompetenceRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) => Monthly(id, request, true, http, tenant, db, ct))
            .RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));
    }

    private static async Task<IResult> Monthly(Guid id, CompetenceRequest request, bool emit, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(request.Competence + "-01", "yyyy-MM-dd", out var month)) return Invalid("competence", "Use AAAA-MM.");
        await Lock(db, tenant.TenantId, $"subscription:{id}", ct);
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (subscription is null) return Results.NotFound();
        var customers = emit ? PortfolioEndpoints.ManagedCustomers(http, db) : PortfolioEndpoints.VisibleCustomers(http, db);
        if (!await customers.AnyAsync(x => x.Id == subscription.CustomerId, ct)) return Results.NotFound();
        await Lock(db, tenant.TenantId, $"customer:{subscription.CustomerId}", ct);
        var existing = await db.Charges.SingleOrDefaultAsync(x => x.SubscriptionId == id && x.Competence == month, ct);
        if (existing is not null) return Results.Ok(new { existing.Id, Competence = request.Competence, PriceCents = subscription.PriceCents, existing.DueDate });
        if (!await db.Customers.AnyAsync(x => x.Id == subscription.CustomerId && x.ArchivedAt == null, ct))
            return Results.Conflict(new { error = "Cliente arquivado ou anonimizado." });
        var firstMonth = new DateOnly(subscription.FirstDueDate.Year, subscription.FirstDueDate.Month, 1);
        var dueDate = DueDate(month, subscription.ReferenceDay);
        if (month < firstMonth || (subscription.EndDate is not null && dueDate >= subscription.EndDate)) return Results.Conflict(new { error = "Competência fora da vigência do vínculo." });
        if (!emit) return Results.Ok(new { Id = (Guid?)null, Competence = request.Competence, subscription.PriceCents, DueDate = dueDate });
        var productName = await db.Products.Where(x => x.Id == subscription.ProductId).Select(x => x.Name).SingleAsync(ct);
        var charge = new Charge { CustomerId = subscription.CustomerId, SubscriptionId = id, Competence = month, Description = productName, Amount = subscription.PriceCents / 100m, DueDate = dueDate };
        await BillingEndpoints.PersistChargeAsync(charge, 1, http, tenant, db, ct);
        return Results.Created($"/charges/{charge.Id}", new { charge.Id, Competence = request.Competence, subscription.PriceCents, charge.DueDate });
    }

    private static DateOnly DueDate(DateOnly month, int day) => new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
    private static DateOnly? NextDueDate(Subscription subscription, DateOnly today, HashSet<DateOnly?> emitted)
    {
        var month = new DateOnly(subscription.FirstDueDate.Year, subscription.FirstDueDate.Month, 1);
        var current = new DateOnly(today.Year, today.Month, 1);
        if (month < current) month = current;
        while (true)
        {
            var due = DueDate(month, subscription.ReferenceDay);
            if (subscription.EndDate is not null && due >= subscription.EndDate) return null;
            if (due >= today && !emitted.Contains(month)) return due;
            if (month.Year == 9999 && month.Month == 12) return null;
            month = month.AddMonths(1);
        }
    }
    private static bool Valid(ProductRequest r) => !string.IsNullOrWhiteSpace(r.Name) && r.DefaultPriceCents is > 0 and <= 999999999999999999 && r.Periodicity == "monthly";
    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
    internal static async Task Lock(EasyCobDbContext db, Guid tenantId, string key, CancellationToken ct)
    {
        if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"{tenantId}|{key}"}, 0))", ct);
    }
}

internal sealed record ProductRequest(string Name, string? Description, long DefaultPriceCents, bool Active, string Periodicity);
internal sealed record SubscriptionRequest(Guid ProductId, long PriceCents, DateOnly StartDate, DateOnly FirstDueDate, int ReferenceDay);
internal sealed record EndSubscriptionRequest(DateOnly EffectiveDate);
internal sealed record CompetenceRequest(string Competence);
