using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace EasyCob.IntegrationTests;

public sealed class PostgresMonthlyTests
{
    [PostgresFact]
    public async Task ConcurrentCustomerAndChargeRequests_Postgres_ProduceOneRecord()
    {
        var connection = Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES");
        using var factory = new PostgresFactory(connection!);
        var tenantId = Guid.NewGuid();
        using var client = factory.CreateClient();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            await db.Database.MigrateAsync();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Sintético", TimeZone = "America/Sao_Paulo" });
            await db.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/products")).StatusCode);
        Guid portfolioId;
        using (var setup = factory.Services.CreateScope())
        {
            setup.ServiceProvider.GetRequiredService<EasyCob.Core.Tenancy.TenantContext>().TenantId = tenantId;
            portfolioId = await CustomerTestData.PortfolioAsync(setup.ServiceProvider.GetRequiredService<EasyCobDbContext>(), tenantId);
        }
        var document = CustomerTestData.Document();
        var customerRequests = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => client.PostAsJsonAsync("/customers", new { name = "Alfa", document = i == 0 ? document : document.Insert(4, "."), portfolioId })));
        Assert.Single(customerRequests, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(customerRequests, x => x.StatusCode == HttpStatusCode.Conflict);
        var customerId = (await customerRequests.Single(x => x.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var product = await client.PostAsJsonAsync("/products", new { name = "Mensal", description = "Teste", defaultPriceCents = 15000, active = true, periodicity = "monthly" });
        var productId = (await product.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var subscription = await client.PostAsJsonAsync($"/customers/{customerId}/subscriptions", new { productId, priceCents = 12000, startDate = "2027-01-01", firstDueDate = "2027-01-31", referenceDay = 31 });
        var subscriptionId = (await subscription.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-01" })));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        var ids = new List<Guid>();
        foreach (var response in responses) ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Single(ids.Distinct());
        var repeat = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-01" });
        Assert.Equal(ids[0], (await repeat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        using var verifyScope = factory.Services.CreateScope();
        verifyScope.ServiceProvider.GetRequiredService<EasyCob.Core.Tenancy.TenantContext>().TenantId = tenantId;
        var verify = verifyScope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        Assert.Equal(1, await verify.Charges.CountAsync(x => x.SubscriptionId == subscriptionId));
        Assert.Equal(1, await verify.Installments.CountAsync(x => x.ChargeId == ids[0]));
        Assert.Equal(1, await verify.OutboxMessages.CountAsync(x => x.Type == "billing.charge-created.v1"));
        using (var lostResponse = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-02" }))
            Assert.Equal(HttpStatusCode.Created, lostResponse.StatusCode);
        var retried = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-02" });
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        var summary = await client.GetFromJsonAsync<JsonElement>("/finance/summary");
        Assert.Equal(240m, summary.GetProperty("receivable").GetDecimal());
        Assert.Equal(2, await verify.Charges.CountAsync(x => x.SubscriptionId == subscriptionId));
        var concurrent = await Task.WhenAll(
            client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-03" }),
            client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/end", new { effectiveDate = "2027-03-31" }));
        Assert.Equal(HttpStatusCode.NoContent, concurrent[1].StatusCode);
        Assert.Contains(concurrent[0].StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict });
        var afterEnd = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-03" });
        Assert.Equal(concurrent[0].StatusCode == HttpStatusCode.Created ? HttpStatusCode.OK : HttpStatusCode.Conflict, afterEnd.StatusCode);
        Assert.InRange(await verify.Charges.CountAsync(x => x.SubscriptionId == subscriptionId && x.Competence == new DateOnly(2027, 3, 1)), 0, 1);
        var financeId = await verify.Users.Where(x => x.Role == UserRole.Finance).Select(x => x.Id).FirstAsync();
        client.DefaultRequestHeaders.Remove("X-Role");
        client.DefaultRequestHeaders.Add("X-Role", "Owner");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/portfolios")).StatusCode);
        var portfolioRequests = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => client.PostAsJsonAsync("/portfolios", new { name = i == 0 ? "Carteira Teste" : "carteira teste", responsibleUserId = financeId, active = true })));
        Assert.Single(portfolioRequests, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(portfolioRequests, x => x.StatusCode == HttpStatusCode.Conflict);
    }

    private sealed class PostgresFactory(string connection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<EasyCobDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<EasyCobDbContext>>();
                services.RemoveAll<IDatabaseProvider>();
                services.RemoveAll<EasyCobDbContext>();
                services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(connection));
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            });
        }
    }
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")))
            Skip = "Defina EASYCOB_TEST_POSTGRES para executar contra PostgreSQL isolado.";
    }
}
