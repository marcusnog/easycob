using System.Security.Claims;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyCob.Api.Endpoints;

internal static class PortfolioEndpoints
{
    public static void MapPortfolios(this WebApplication app)
    {
        var group = app.MapGroup("/portfolios").RequireAuthorization();
        group.MapGet("/", async (bool? active, int? page, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = VisiblePortfolios(http, db);
            if (active is not null) query = query.Where(x => x.Active == active);
            var portfolios = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50).ToListAsync(ct);
            var result = new List<object>();
            foreach (var portfolio in portfolios)
            {
                var customers = db.Customers.Where(x => x.PortfolioId == portfolio.Id && x.ArchivedAt == null);
                var charges = db.Charges.Where(x => customers.Any(c => c.Id == x.CustomerId) && x.Status != ChargeStatus.Cancelled && x.Status != ChargeStatus.Paid);
                var amount = (await charges.SumAsync(x => (decimal?)x.Amount, ct) ?? 0) - (await db.Payments.Where(x => charges.Any(c => c.Id == x.ChargeId)).SumAsync(x => (decimal?)x.Amount, ct) ?? 0);
                result.Add(new { portfolio.Id, portfolio.Name, portfolio.Description, portfolio.ResponsibleUserId, portfolio.Active, CustomerCount = await customers.CountAsync(ct), OpenAmount = amount });
            }
            return Results.Ok(result);
        });
        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var portfolio = await VisiblePortfolios(http, db).SingleOrDefaultAsync(x => x.Id == id, ct);
            if (portfolio is null) return Results.NotFound();
            var customers = db.Customers.Where(x => x.PortfolioId == portfolio.Id && x.ArchivedAt == null);
            var charges = db.Charges.Where(x => customers.Any(c => c.Id == x.CustomerId) && x.Status != ChargeStatus.Cancelled && x.Status != ChargeStatus.Paid);
            var amount = (await charges.SumAsync(x => (decimal?)x.Amount, ct) ?? 0) - (await db.Payments.Where(x => charges.Any(c => c.Id == x.ChargeId)).SumAsync(x => (decimal?)x.Amount, ct) ?? 0);
            return Results.Ok(new { portfolio.Id, portfolio.Name, portfolio.Description, portfolio.ResponsibleUserId, portfolio.Active, CustomerCount = await customers.CountAsync(ct), OpenAmount = amount });
        });
        group.MapPost("/", async (PortfolioRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var error = await Validate(request, db, ct);
            if (error is not null) return error;
            var name = request.Name.Trim();
            if (await db.Portfolios.AnyAsync(x => x.NormalizedName == name.ToUpperInvariant(), ct)) return Results.Conflict(new { error = "Já existe carteira com este nome." });
            var portfolio = new Portfolio { Name = name, NormalizedName = name.ToUpperInvariant(), Description = request.Description?.Trim(), ResponsibleUserId = request.ResponsibleUserId, Active = request.Active };
            db.Portfolios.Add(portfolio);
            db.Audit(http.User, "portfolio.created", nameof(Portfolio), portfolio.Id);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (Duplicate(e)) { return Results.Conflict(new { error = "Já existe carteira com este nome." }); }
            return Results.Created($"/portfolios/{portfolio.Id}", new { portfolio.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
        group.MapPut("/{id:guid}", async (Guid id, PortfolioRequest request, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var error = await Validate(request, db, ct);
            if (error is not null) return error;
            await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"portfolio:{id}", ct);
            var portfolio = await db.Portfolios.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (portfolio is null) return Results.NotFound();
            if (await db.Portfolios.AnyAsync(x => x.Id != id && x.NormalizedName == request.Name.Trim().ToUpperInvariant(), ct)) return Results.Conflict(new { error = "Já existe carteira com este nome." });
            portfolio.Name = request.Name.Trim(); portfolio.NormalizedName = portfolio.Name.ToUpperInvariant(); portfolio.Description = request.Description?.Trim(); portfolio.ResponsibleUserId = request.ResponsibleUserId; portfolio.Active = request.Active;
            db.Audit(http.User, "portfolio.updated", nameof(Portfolio), id);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (Duplicate(e)) { return Results.Conflict(new { error = "Já existe carteira com este nome." }); }
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
    }

    internal static IQueryable<Portfolio> VisiblePortfolios(HttpContext http, EasyCobDbContext db)
    {
        var query = db.Portfolios.AsQueryable();
        if (http.User.IsInRole("Collector"))
        {
            var subject = http.User.FindFirstValue("sub");
            query = query.Where(x => db.Users.Any(u => u.Id == x.ResponsibleUserId && u.ExternalId == subject && u.Active));
        }
        return query;
    }
    internal static IQueryable<Portfolio> ManagedPortfolios(HttpContext http, EasyCobDbContext db)
    {
        if (!http.User.IsInRole("Collector") && !http.User.IsInRole("Finance")) return db.Portfolios;
        var subject = http.User.FindFirstValue("sub");
        return db.Portfolios.Where(x => db.Users.Any(u => u.Id == x.ResponsibleUserId && u.ExternalId == subject && u.Active));
    }
    internal static IQueryable<Customer> VisibleCustomers(HttpContext http, EasyCobDbContext db)
    {
        if (!http.User.IsInRole("Collector")) return db.Customers;
        var portfolios = VisiblePortfolios(http, db);
        return db.Customers.Where(x => x.PortfolioId != null && portfolios.Any(p => p.Id == x.PortfolioId));
    }
    internal static IQueryable<Customer> ManagedCustomers(HttpContext http, EasyCobDbContext db)
    {
        if (!http.User.IsInRole("Collector") && !http.User.IsInRole("Finance")) return db.Customers;
        var portfolios = ManagedPortfolios(http, db);
        var includeUnassigned = !http.User.IsInRole("Collector");
        return db.Customers.Where(x => (x.PortfolioId == null && includeUnassigned) || (x.PortfolioId != null && portfolios.Any(p => p.Id == x.PortfolioId)));
    }
    private static async Task<IResult?> Validate(PortfolioRequest request, EasyCobDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Nome é obrigatório."] });
        if (!await db.Users.AnyAsync(x => x.Id == request.ResponsibleUserId && x.Active && (x.Role == UserRole.Collector || x.Role == UserRole.Finance), ct))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["responsibleUserId"] = ["Responsável deve ser Collector ou Finance ativo da empresa."] });
        return null;
    }
    private static bool Duplicate(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_portfolios_tenant_id_normalized_name" };
}

internal sealed record PortfolioRequest(string Name, string? Description, Guid ResponsibleUserId, bool Active);
