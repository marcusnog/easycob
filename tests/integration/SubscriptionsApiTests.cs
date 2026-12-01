using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.IntegrationTests;

[Collection(ApiTestCollection.Name)]
public sealed class SubscriptionsApiTests : IClassFixture<EasyCobApiFactory>
{
    private readonly EasyCobApiFactory factory;

    public SubscriptionsApiTests(EasyCobApiFactory factory) => this.factory = factory;

    private HttpClient ClientFor(Guid tenant, string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", role);
        return client;
    }

    private IServiceScope ScopeFor(Guid tenantId)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
        return scope;
    }

    // Tenant próprio em UTC: "hoje" fica determinístico e independente dos demais testes.
    private Guid NewTenant()
    {
        var id = Guid.NewGuid();
        using var scope = ScopeFor(id);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        db.Tenants.Add(new Tenant { Id = id, Name = "Assinaturas", TimeZone = "UTC" });
        db.SaveChanges();
        return id;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<(Guid CustomerId, Guid ProductId)> SeedAsync(Guid tenantId, decimal price = 49.9m)
    {
        using var scope = ScopeFor(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var customer = new Customer { Name = "Cliente" };
        var product = new Product { Name = "Plano Básico", UnitPrice = price };
        db.Customers.Add(customer);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return (customer.Id, product.Id);
    }

    private async Task<Guid> SeedSubscriptionAsync(Guid tenantId, DateOnly nextDueDate, int dayOfMonth, SubscriptionStatus status = SubscriptionStatus.Active, DateOnly? endDate = null)
    {
        var (customerId, productId) = await SeedAsync(tenantId);
        using var scope = ScopeFor(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var subscription = new Subscription
        {
            CustomerId = customerId,
            ProductId = productId,
            Description = "Plano Básico",
            Amount = 50m,
            DayOfMonth = dayOfMonth,
            NextDueDate = nextDueDate,
            EndDate = endDate,
            Status = status
        };
        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return subscription.Id;
    }

    private async Task<Subscription> LoadAsync(Guid tenantId, Guid id)
    {
        using var scope = ScopeFor(tenantId);
        return await scope.ServiceProvider.GetRequiredService<EasyCobDbContext>().Subscriptions.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors").Clone();
    }

    [Fact]
    public async Task CreateSubscription_NoAmount_UsesProductPrice()
    {
        var tenant = NewTenant();
        var (customerId, productId) = await SeedAsync(tenant, 49.9m);
        var start = Today.AddDays(3);
        var client = ClientFor(tenant, "Finance");

        var response = await client.PostAsJsonAsync("/subscriptions", new { customerId, productId, dayOfMonth = start.Day, startDate = start });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal($"/subscriptions/{id}", response.Headers.Location!.OriginalString);
        var subscription = await LoadAsync(tenant, id);
        Assert.Equal(49.9m, subscription.Amount);
        Assert.Equal("Plano Básico", subscription.Description);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(start, subscription.NextDueDate);
    }

    [Fact]
    public async Task CreateSubscription_CustomerFromOtherTenant_ReturnsValidationProblemOnCustomerId()
    {
        var tenant = NewTenant();
        var other = NewTenant();
        var (_, productId) = await SeedAsync(tenant);
        var (foreignCustomerId, _) = await SeedAsync(other);
        var start = Today.AddDays(3);

        var response = await ClientFor(tenant, "Finance")
            .PostAsJsonAsync("/subscriptions", new { customerId = foreignCustomerId, productId, dayOfMonth = start.Day, startDate = start });

        var errors = await ErrorsAsync(response);
        Assert.True(errors.TryGetProperty("customerId", out _));
        Assert.False(errors.TryGetProperty("productId", out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task CreateSubscription_DayOutOfRange_ReturnsValidationProblemOnDayOfMonth(int day)
    {
        var tenant = NewTenant();
        var (customerId, productId) = await SeedAsync(tenant);

        var response = await ClientFor(tenant, "Finance")
            .PostAsJsonAsync("/subscriptions", new { customerId, productId, dayOfMonth = day, startDate = Today.AddDays(3) });

        var errors = await ErrorsAsync(response);
        Assert.True(errors.TryGetProperty("dayOfMonth", out _));
    }

    [Fact]
    public async Task CreateSubscription_StartDayDiffersFromDayOfMonth_ReturnsValidationProblemOnStartDate()
    {
        var tenant = NewTenant();
        var (customerId, productId) = await SeedAsync(tenant);
        var start = Today.AddDays(3);
        var otherDay = start.Day == 10 ? 11 : 10;

        var response = await ClientFor(tenant, "Finance")
            .PostAsJsonAsync("/subscriptions", new { customerId, productId, dayOfMonth = otherDay, startDate = start });

        var errors = await ErrorsAsync(response);
        Assert.Equal("Data de início deve cair no dia do vencimento.", errors.GetProperty("startDate")[0].GetString());
    }

    [Fact]
    public async Task CreateSubscription_PastStartOrEndBeforeStart_ReturnsValidationProblem()
    {
        var tenant = NewTenant();
        var (customerId, productId) = await SeedAsync(tenant);
        var client = ClientFor(tenant, "Finance");
        var past = Today.AddDays(-1);
        var start = Today.AddDays(3);

        var pastErrors = await ErrorsAsync(await client.PostAsJsonAsync("/subscriptions",
            new { customerId, productId, dayOfMonth = past.Day, startDate = past }));
        Assert.True(pastErrors.TryGetProperty("startDate", out _));

        var endErrors = await ErrorsAsync(await client.PostAsJsonAsync("/subscriptions",
            new { customerId, productId, dayOfMonth = start.Day, startDate = start, endDate = start.AddDays(-1) }));
        Assert.True(endErrors.TryGetProperty("endDate", out _));

        var amountErrors = await ErrorsAsync(await client.PostAsJsonAsync("/subscriptions",
            new { customerId, productId, amount = 0.004m, dayOfMonth = start.Day, startDate = start }));
        Assert.True(amountErrors.TryGetProperty("amount", out _));
    }

    [Fact]
    public async Task CreateSubscription_ViewerOrCollector_IsForbidden()
    {
        var tenant = NewTenant();
        var (customerId, productId) = await SeedAsync(tenant);
        var start = Today.AddDays(3);
        var body = new { customerId, productId, dayOfMonth = start.Day, startDate = start };

        Assert.Equal(HttpStatusCode.Forbidden, (await ClientFor(tenant, "Viewer").PostAsJsonAsync("/subscriptions", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientFor(tenant, "Collector").PostAsJsonAsync("/subscriptions", body)).StatusCode);
    }

    [Fact]
    public async Task Resume_AfterLongPause_SetsNextDueDateToFirstCycleFromToday()
    {
        var tenant = NewTenant();
        var staleDue = new DateOnly(Today.Year - 1, Today.Month, 1);
        var id = await SeedSubscriptionAsync(tenant, staleDue, 1, SubscriptionStatus.Paused);

        var response = await ClientFor(tenant, "Finance").PostAsync($"/subscriptions/{id}/resume", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var expected = staleDue;
        while (expected < Today) expected = SubscriptionCycle.Next(expected, 1);
        var subscription = await LoadAsync(tenant, id);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(expected, subscription.NextDueDate);
        Assert.True(subscription.NextDueDate >= Today);
    }

    [Fact]
    public async Task Resume_FirstFutureDueAfterEndDate_FinishesSubscription()
    {
        var tenant = NewTenant();
        var staleDue = new DateOnly(Today.Year - 1, Today.Month, 1);
        var id = await SeedSubscriptionAsync(tenant, staleDue, 1, SubscriptionStatus.Paused, endDate: Today.AddDays(-1));

        var response = await ClientFor(tenant, "Finance").PostAsync($"/subscriptions/{id}/resume", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(SubscriptionStatus.Finished, (await LoadAsync(tenant, id)).Status);
    }

    [Fact]
    public async Task Resume_NotPaused_ReturnsConflict()
    {
        var tenant = NewTenant();
        var id = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5);

        Assert.Equal(HttpStatusCode.Conflict, (await ClientFor(tenant, "Finance").PostAsync($"/subscriptions/{id}/resume", null)).StatusCode);
    }

    [Fact]
    public async Task PauseAndCancel_FollowStatusRules()
    {
        var tenant = NewTenant();
        var due = Today.AddDays(10);
        var id = await SeedSubscriptionAsync(tenant, due, due.Day);
        var client = ClientFor(tenant, "Admin");

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/subscriptions/{id}/pause", null)).StatusCode);
        var paused = await LoadAsync(tenant, id);
        Assert.Equal(SubscriptionStatus.Paused, paused.Status);
        Assert.Equal(due, paused.NextDueDate);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/subscriptions/{id}/pause", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/subscriptions/{id}/cancel", null)).StatusCode);
        var cancelled = await LoadAsync(tenant, id);
        Assert.Equal(SubscriptionStatus.Cancelled, cancelled.Status);
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/subscriptions/{id}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/subscriptions/{id}/resume", null)).StatusCode);
    }

    [Fact]
    public async Task Cancel_AlreadyCancelled_ReturnsConflict()
    {
        var tenant = NewTenant();
        var id = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5, SubscriptionStatus.Cancelled);

        Assert.Equal(HttpStatusCode.Conflict, (await ClientFor(tenant, "Finance").PostAsync($"/subscriptions/{id}/cancel", null)).StatusCode);
    }

    [Fact]
    public async Task Cancel_Finished_ReturnsConflict()
    {
        var tenant = NewTenant();
        var id = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5, SubscriptionStatus.Finished);

        Assert.Equal(HttpStatusCode.Conflict, (await ClientFor(tenant, "Finance").PostAsync($"/subscriptions/{id}/cancel", null)).StatusCode);
    }

    [Fact]
    public async Task UpdateAmount_DoesNotChangeExistingCharges()
    {
        var tenant = NewTenant();
        var due = Today.AddDays(10);
        var id = await SeedSubscriptionAsync(tenant, due, due.Day);
        Guid chargeId;
        using (var scope = ScopeFor(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            var subscription = await db.Subscriptions.SingleAsync(x => x.Id == id);
            var charge = new Charge
            {
                CustomerId = subscription.CustomerId,
                SubscriptionId = id,
                PeriodDate = due,
                Description = "Plano Básico",
                Amount = 50m,
                DueDate = due
            };
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            chargeId = charge.Id;
        }

        var newDay = due.Day == 20 ? 21 : 20;
        var response = await ClientFor(tenant, "Finance").PutAsJsonAsync($"/subscriptions/{id}", new { amount = 80.555m, dayOfMonth = newDay });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var updated = await LoadAsync(tenant, id);
        Assert.Equal(80.56m, updated.Amount);
        Assert.Equal(newDay, updated.DayOfMonth);
        Assert.Equal(due, updated.NextDueDate);
        using var check = ScopeFor(tenant);
        var existing = await check.ServiceProvider.GetRequiredService<EasyCobDbContext>().Charges.AsNoTracking().SingleAsync(x => x.Id == chargeId);
        Assert.Equal(50m, existing.Amount);
    }

    [Fact]
    public async Task UpdateSubscription_CancelledOrInvalid_IsRejected()
    {
        var tenant = NewTenant();
        var cancelled = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5, SubscriptionStatus.Cancelled);
        var active = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5);
        var client = ClientFor(tenant, "Finance");

        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/subscriptions/{cancelled}", new { amount = 10m, dayOfMonth = 5 })).StatusCode);
        var errors = await ErrorsAsync(await client.PutAsJsonAsync($"/subscriptions/{active}", new { amount = 10m, dayOfMonth = 40 }));
        Assert.True(errors.TryGetProperty("dayOfMonth", out _));
        var amountErrors = await ErrorsAsync(await client.PutAsJsonAsync($"/subscriptions/{active}", new { amount = 0m, dayOfMonth = 5 }));
        Assert.True(amountErrors.TryGetProperty("amount", out _));
    }

    [Fact]
    public async Task Subscriptions_OtherTenant_ReturnsNotFound()
    {
        var tenant = NewTenant();
        var other = NewTenant();
        var id = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5);
        var foreign = ClientFor(other, "Owner");

        Assert.Equal(HttpStatusCode.OK, (await ClientFor(tenant, "Viewer").GetAsync($"/subscriptions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/subscriptions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PutAsJsonAsync($"/subscriptions/{id}", new { amount = 10m, dayOfMonth = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync($"/subscriptions/{id}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync($"/subscriptions/{id}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync($"/subscriptions/{id}/cancel", null)).StatusCode);
        Assert.DoesNotContain(id.ToString(), await foreign.GetStringAsync("/subscriptions"));
    }

    [Fact]
    public async Task ListSubscriptions_FiltersByStatusAndCustomer_AllRolesCanRead()
    {
        var tenant = NewTenant();
        var active = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5);
        var paused = await SeedSubscriptionAsync(tenant, Today.AddDays(10), 5, SubscriptionStatus.Paused);
        var viewer = ClientFor(tenant, "Viewer");

        var byStatus = await viewer.GetStringAsync("/subscriptions?status=Paused");
        Assert.Contains(paused.ToString(), byStatus);
        Assert.DoesNotContain(active.ToString(), byStatus);

        var customerId = (await LoadAsync(tenant, active)).CustomerId;
        var byCustomer = await viewer.GetStringAsync($"/subscriptions?customerId={customerId}");
        Assert.Contains(active.ToString(), byCustomer);
        Assert.DoesNotContain(paused.ToString(), byCustomer);
    }

    private sealed record IdResponse(Guid Id);
}
