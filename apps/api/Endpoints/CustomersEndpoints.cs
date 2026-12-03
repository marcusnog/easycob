using EasyCob.Core.Data;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Billing;
using Microsoft.EntityFrameworkCore;
using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;
using Npgsql;

namespace EasyCob.Api.Endpoints;

internal static class CustomersEndpoints
{
    public static void MapCustomers(this WebApplication app)
    {
        var group = app.MapGroup("/customers").RequireAuthorization();

        group.MapGet("/", async (string? search, bool? withoutPortfolio, int? page, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = PortfolioEndpoints.VisibleCustomers(http, db).Where(x => x.ArchivedAt == null);
            if (withoutPortfolio == true) query = query.Where(x => x.PortfolioId == null);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                var document = DocumentRules.Normalize(term);
                query = db.Database.IsNpgsql()
                    ? query.Where(x => EF.Functions.ILike(x.Name, $"%{term}%") || (document != null && x.Document != null && x.Document.Contains(document)))
                    : query.Where(x => x.Name.ToLower().Contains(term.ToLower()) || (document != null && x.Document != null && x.Document.Contains(document)));
            }
            var customers = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50).ToListAsync(ct);
            var ids = customers.Select(x => x.Id).ToArray();
            var contacts = await db.Contacts.Where(x => ids.Contains(x.CustomerId)).ToListAsync(ct);
            var portfolioIds = customers.Where(x => x.PortfolioId != null).Select(x => x.PortfolioId!.Value).Distinct().ToArray();
            var activePortfolios = (await db.Portfolios.Where(x => portfolioIds.Contains(x.Id) && x.Active).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            return customers.Select(x => new { x.Id, x.Name, x.Document, x.PortfolioId, x.CreatedAt, CollectionIneligibleReason = CollectionReason(x, contacts.Where(c => c.CustomerId == x.Id), activePortfolios) }).ToList();
        });

        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var customer = await PortfolioEndpoints.VisibleCustomers(http, db).SingleOrDefaultAsync(x => x.Id == id && x.ArchivedAt == null, ct);
            if (customer is null) return Results.NotFound();
            var contacts = await db.Contacts.Where(c => c.CustomerId == id).ToListAsync(ct);
            var active = (await db.Portfolios.Where(p => p.Id == customer.PortfolioId && p.Active).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            return Results.Ok(new { customer.Id, customer.Name, customer.Document, customer.PortfolioId, CollectionIneligibleReason = CollectionReason(customer, contacts, active), Contacts = contacts });
        });

        group.MapPost("/", async (CustomerRequest request, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return Invalid("name", "Nome é obrigatório.");
            if (request.PortfolioId is null) return Invalid("portfolioId", "Carteira é obrigatória.");
            if (request.PortfolioId is not null) await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"portfolio:{request.PortfolioId}", ct);
            if (request.PortfolioId is not null && !await PortfolioEndpoints.ManagedPortfolios(http, db).AnyAsync(x => x.Id == request.PortfolioId && x.Active, ct)) return Invalid("portfolioId", "Carteira não encontrada ou inativa.");
            var document = DocumentRules.Normalize(request.Document);
            if (!DocumentRules.IsValid(document)) return Invalid("document", "CPF ou CNPJ inválido.");
            var duplicate = await db.Customers.Where(x => x.Document == document).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            if (duplicate is not null) return DocumentConflict(await PortfolioEndpoints.VisibleCustomers(http, db).AnyAsync(x => x.Id == duplicate, ct) ? duplicate : null);

            var customer = new Customer { Name = request.Name.Trim(), Document = document, PortfolioId = request.PortfolioId };
            db.Customers.Add(customer);
            db.Audit(http.User, "customer.created", nameof(Customer), customer.Id);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicateDocument(e)) { return await DocumentConflictAsync(http, db, document!, ct); }
            return Results.Created($"/customers/{customer.Id}", new { customer.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        group.MapPut("/{id:guid}", async (Guid id, CustomerRequest request, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return Invalid("name", "Nome é obrigatório.");
            var customer = await PortfolioEndpoints.ManagedCustomers(http, db).SingleOrDefaultAsync(x => x.Id == id && x.ArchivedAt == null, ct);
            if (customer is null) return Results.NotFound();
            if (request.PortfolioId is null && customer.PortfolioId is null) return Invalid("portfolioId", "Carteira é obrigatória.");
            if (request.PortfolioId is not null && request.PortfolioId != customer.PortfolioId) await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"portfolio:{request.PortfolioId}", ct);
            var selectablePortfolios = customer.PortfolioId is null && http.User.IsInRole("Finance") ? PortfolioEndpoints.VisiblePortfolios(http, db) : PortfolioEndpoints.ManagedPortfolios(http, db);
            if (request.PortfolioId is not null && request.PortfolioId != customer.PortfolioId && !await selectablePortfolios.AnyAsync(x => x.Id == request.PortfolioId && x.Active, ct)) return Invalid("portfolioId", "Carteira não encontrada ou inativa.");
            var document = DocumentRules.Normalize(request.Document);
            if (!DocumentRules.IsValid(document)) return Invalid("document", "CPF ou CNPJ inválido.");
            var duplicate = await db.Customers.Where(x => x.Id != id && x.Document == document).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            if (duplicate is not null) return DocumentConflict(await PortfolioEndpoints.VisibleCustomers(http, db).AnyAsync(x => x.Id == duplicate, ct) ? duplicate : null);
            customer.Name = request.Name.Trim();
            customer.Document = document;
            customer.PortfolioId = request.PortfolioId ?? customer.PortfolioId;
            db.Audit(http.User, "customer.updated", nameof(Customer), id);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicateDocument(e)) { return await DocumentConflictAsync(http, db, document!, ct); }
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        group.MapDelete("/{id:guid}", async (Guid id, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"customer:{id}", ct);
            var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == id && x.ArchivedAt == null, ct);
            if (customer is null) return Results.NotFound();
            customer.ArchivedAt = DateTimeOffset.UtcNow;
            db.Audit(http.User, "customer.archived", nameof(Customer), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));

        group.MapPost("/{customerId:guid}/contacts", async (Guid customerId, ContactRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (!await PortfolioEndpoints.ManagedCustomers(http, db).AnyAsync(x => x.Id == customerId && x.ArchivedAt == null, ct)) return Results.NotFound();
            var phone = PhoneRules.Normalize(request.Phone);
            var email = EmptyToNull(request.Email);
            if (!string.IsNullOrWhiteSpace(request.Phone) && phone is null) return Invalid("phone", "Telefone deve conter de 10 a 15 dígitos.");
            if (phone is null && email is null) return Invalid("contact", "Informe telefone ou e-mail.");
            if (request.WhatsAppOptIn && phone is null) return Invalid("phone", "Telefone é obrigatório para consentimento WhatsApp.");
            var contact = new Contact
            {
                CustomerId = customerId,
                Phone = phone,
                Email = email,
                WhatsAppOptIn = request.WhatsAppOptIn,
                ConsentAt = request.WhatsAppOptIn ? DateTimeOffset.UtcNow : null,
                ConsentSource = request.WhatsAppOptIn ? EmptyToNull(request.ConsentSource) ?? "manual" : null
            };
            db.Contacts.Add(contact);
            db.Audit(http.User, "contact.created", nameof(Contact), contact.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/customers/{customerId}/contacts/{contact.Id}", new { contact.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        group.MapPut("/{customerId:guid}/contacts/{id:guid}/consent", async (Guid customerId, Guid id, ConsentRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (!await PortfolioEndpoints.ManagedCustomers(http, db).AnyAsync(x => x.Id == customerId && x.ArchivedAt == null, ct)) return Results.NotFound();
            var contact = await db.Contacts.SingleOrDefaultAsync(x => x.Id == id && x.CustomerId == customerId, ct);
            if (contact is null) return Results.NotFound();
            if (request.OptIn && PhoneRules.Normalize(contact.Phone) is null) return Invalid("phone", "Contato sem telefone válido.");
            contact.WhatsAppOptIn = request.OptIn;
            contact.ConsentAt = request.OptIn ? DateTimeOffset.UtcNow : contact.ConsentAt;
            contact.ConsentSource = request.OptIn ? EmptyToNull(request.Source) ?? "manual" : contact.ConsentSource;
            contact.OptOutAt = request.OptIn ? null : DateTimeOffset.UtcNow;
            contact.OptOutReason = request.OptIn ? null : EmptyToNull(request.Reason) ?? "solicitado";
            db.Audit(http.User, request.OptIn ? "contact.opted-in" : "contact.opted-out", nameof(Contact), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));

        group.MapPost("/import", async (IFormFile file, Guid? portfolioId, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (file.Length is 0 or > 10_485_760) return Invalid("file", "Arquivo CSV deve ter até 10 MiB.");
            if (portfolioId is null) return Invalid("portfolioId", "Carteira é obrigatória.");
            await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"portfolio:{portfolioId}", ct);
            if (!await PortfolioEndpoints.ManagedPortfolios(http, db).AnyAsync(x => x.Id == portfolioId && x.Active, ct)) return Invalid("portfolioId", "Carteira não encontrada ou inativa.");
            var existing = (await db.Customers.Where(x => x.Document != null).Select(x => x.Document!).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var created = 0;
            var skipped = 0;
            try
            {
                await using var stream = file.OpenReadStream();
                using var text = new StreamReader(stream);
                using var csv = new CsvReader(text, new CsvConfiguration(CultureInfo.InvariantCulture)
                {
                    PrepareHeaderForMatch = args => args.Header.Replace("_", "").Replace(" ", "").Trim().ToLowerInvariant(),
                    MissingFieldFound = null,
                    HeaderValidated = null
                });
                await foreach (var row in csv.GetRecordsAsync<CustomerCsvRow>(ct))
                {
                    if (string.IsNullOrWhiteSpace(row.Name)) return Invalid("csv", $"Nome ausente na linha {csv.Parser.Row}.");
                    var document = DocumentRules.Normalize(row.Document);
                    if (!DocumentRules.IsValid(document)) return Invalid("csv", $"CPF ou CNPJ inválido na linha {csv.Parser.Row}.");
                    if (document is not null && !existing.Add(document)) { skipped++; continue; }
                    var customer = new Customer { Name = row.Name.Trim(), Document = document, PortfolioId = portfolioId };
                    db.Customers.Add(customer);
                    var phone = PhoneRules.Normalize(row.Phone);
                    var email = EmptyToNull(row.Email);
                    if (!string.IsNullOrWhiteSpace(row.Phone) && phone is null) return Invalid("csv", $"Telefone inválido na linha {csv.Parser.Row}.");
                    if (row.WhatsAppOptIn && phone is null) return Invalid("csv", $"Opt-in sem telefone na linha {csv.Parser.Row}.");
                    if (phone is not null || email is not null)
                        db.Contacts.Add(new Contact
                        {
                            CustomerId = customer.Id,
                            Phone = phone,
                            Email = email,
                            WhatsAppOptIn = row.WhatsAppOptIn && phone is not null,
                            ConsentAt = row.WhatsAppOptIn && phone is not null ? DateTimeOffset.UtcNow : null,
                            ConsentSource = row.WhatsAppOptIn && phone is not null ? "importacao" : null
                        });
                    created++;
                }
            }
            catch (CsvHelperException) { return Invalid("csv", "CSV inválido; confira cabeçalhos e tipos dos campos."); }
            db.Audit(http.User, "customers.imported", nameof(Customer), Guid.Empty);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicateDocument(e)) { return DocumentConflict(); }
            return Results.Ok(new { created, skipped });
        }).DisableAntiforgery().RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));

        group.MapGet("/{id:guid}/export", async (Guid id, EasyCobDbContext db, CancellationToken ct) =>
        {
            var customer = await db.Customers.Where(x => x.Id == id).Select(x => new
            {
                x.Id,
                x.Name,
                x.Document,
                x.CreatedAt,
                x.ArchivedAt,
                Contacts = db.Contacts.Where(c => c.CustomerId == id).Select(c => new { c.Email, c.Phone, c.WhatsAppOptIn, c.ConsentAt, c.OptOutAt }).ToArray(),
                Charges = db.Charges.Where(c => c.CustomerId == id).Select(c => new
                {
                    c.Id,
                    c.Description,
                    c.Amount,
                    c.DueDate,
                    c.Status,
                    Payments = db.Payments.Where(p => p.ChargeId == c.Id).Select(p => new { p.Amount, p.PaidAt, p.ExternalId }).ToArray()
                }).ToArray()
            }).SingleOrDefaultAsync(ct);
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));

        group.MapPost("/{id:guid}/anonymize", async (Guid id, HttpContext http, EasyCob.Core.Tenancy.TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            await SubscriptionEndpoints.Lock(db, tenant.TenantId, $"customer:{id}", ct);
            var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (customer is null) return Results.NotFound();
            if (await db.Charges.AnyAsync(x => x.CustomerId == id && x.Status != ChargeStatus.Paid && x.Status != ChargeStatus.Cancelled, ct))
                return Results.Conflict(new { error = "Cliente possui cobrança em aberto." });
            customer.Name = "Titular removido";
            customer.Document = null;
            customer.ArchivedAt = DateTimeOffset.UtcNow;
            foreach (var contact in await db.Contacts.Where(x => x.CustomerId == id).ToListAsync(ct))
            {
                contact.Email = null;
                contact.Phone = null;
                contact.WhatsAppOptIn = false;
                contact.ConsentSource = null;
                contact.OptOutAt = DateTimeOffset.UtcNow;
                contact.OptOutReason = "anonimizacao";
            }
            db.Audit(http.User, "customer.anonymized", nameof(Customer), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
    }

    private static bool IsDuplicateDocument(DbUpdateException e) => e.InnerException is PostgresException
    { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_customers_tenant_id_document" };
    private static IResult DocumentConflict(Guid? id = null) => Results.Conflict(new { error = "Já existe cliente com este documento.", customerId = id });
    private static async Task<IResult> DocumentConflictAsync(HttpContext http, EasyCobDbContext db, string document, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var id = await PortfolioEndpoints.VisibleCustomers(http, db).Where(x => x.Document == document).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        return DocumentConflict(id);
    }
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string? CollectionReason(Customer customer, IEnumerable<Contact> contacts, HashSet<Guid> activePortfolios)
    {
        if (customer.PortfolioId is null) return "sem carteira";
        if (!activePortfolios.Contains(customer.PortfolioId.Value)) return "carteira inativa";
        if (contacts.Any(x => x.OptOutAt != null)) return "opt-out";
        var phones = contacts.Where(x => PhoneRules.Normalize(x.Phone) != null).ToArray();
        if (phones.Length == 0) return "sem WhatsApp válido";
        return phones.Any(x => x.WhatsAppOptIn && x.OptOutAt is null) ? null : "sem consentimento ou opt-out";
    }
    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}

internal sealed record CustomerRequest(string Name, string? Document, Guid? PortfolioId = null);
internal sealed record ContactRequest(string? Phone, string? Email, bool WhatsAppOptIn, string? ConsentSource = null);
internal sealed record ConsentRequest(bool OptIn, string? Source = null, string? Reason = null);
internal sealed class CustomerCsvRow
{
    public string Name { get; set; } = string.Empty;
    public string? Document { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool WhatsAppOptIn { get; set; }
}
