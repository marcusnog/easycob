using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyCob.Core.Composition;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace EasyCob.IntegrationTests;

[Collection("API")]
public sealed class PortfolioTests : IClassFixture<EasyCobApiFactory>
{
    private readonly EasyCobApiFactory factory;
    public PortfolioTests(EasyCobApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task Portfolios_CollectorAndInactive_EnforceVisibilityAndEligibility()
    {
        var tenantId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Carteiras" });
            await db.SaveChangesAsync();
        }
        using var collector = Client(tenantId, "Collector", "collector-a");
        using var other = Client(tenantId, "Collector", "collector-b");
        using var owner = Client(tenantId, "Owner", "owner-a");
        using var finance = Client(tenantId, "Finance", "finance-a");
        await collector.GetAsync("/portfolios");
        await other.GetAsync("/portfolios");
        var userIds = new Dictionary<string, Guid>();
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            foreach (var user in db.Users.Where(x => x.ExternalId.StartsWith("collector-"))) userIds[user.ExternalId] = user.Id;
        }
        var first = await owner.PostAsJsonAsync("/portfolios", new { name = "Carteira A", responsibleUserId = userIds["collector-a"], active = true });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var portfolioId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/portfolios", new { name = "carteira a", responsibleUserId = userIds["collector-b"], active = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.PostAsJsonAsync("/portfolios", new { name = "Carteira B", responsibleUserId = userIds["collector-b"], active = true })).StatusCode);
        var customer = await collector.PostAsJsonAsync("/customers", new { name = "Cliente A", document = Guid.NewGuid().ToString("N"), portfolioId });
        Assert.Equal(HttpStatusCode.Created, customer.StatusCode);
        var customerId = (await customer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Single((await collector.GetFromJsonAsync<JsonElement[]>("/customers"))!);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement[]>("/customers"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/customers/{customerId}")).StatusCode);
        Assert.Single((await finance.GetFromJsonAsync<JsonElement[]>("/portfolios"))!);
        Assert.Equal(HttpStatusCode.OK, (await finance.GetAsync($"/customers/{customerId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await finance.PutAsJsonAsync($"/customers/{customerId}", new { name = "Não permitido", portfolioId })).StatusCode);
        var charge = await owner.PostAsJsonAsync("/charges", new { customerId, description = "Teste", amount = 100m, firstDueDate = "2027-01-10" });
        var chargeId = (await charge.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await finance.PostAsJsonAsync($"/charges/{chargeId}/payments", new { amount = 1m })).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement[]>($"/charges?customerId={customerId}"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/charges/{chargeId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/messages/preview", new { chargeId, messageTemplateId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"/portfolios/{portfolioId}", new { name = "Carteira A", responsibleUserId = userIds["collector-a"], active = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/customers", new { name = "Novo", portfolioId })).StatusCode);
        using var verify = factory.Services.CreateScope();
        verify.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
        var recipient = await MessageRecipient.ResolveAsync(verify.ServiceProvider.GetRequiredService<EasyCobDbContext>(), tenantId, customerId, default);
        Assert.Equal("portfolio-inactive", recipient.IneligibleReason);
        var context = await ChargeMessageContext.LoadAsync(verify.ServiceProvider.GetRequiredService<EasyCobDbContext>(), tenantId, chargeId, null, new DateOnly(2027, 1, 1), default);
        Assert.Equal("portfolio-inactive", context!.IneligibleReason);
    }

    private HttpClient Client(Guid tenantId, string role, string subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Role", role);
        client.DefaultRequestHeaders.Add("X-Subject", subject);
        return client;
    }
}
