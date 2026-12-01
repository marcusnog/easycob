using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Messaging;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using EasyCob.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyCob.IntegrationTests;

public sealed class SubscriptionBillerTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        var database = Guid.NewGuid().ToString();
        services.AddScoped<TenantContext>();
        services.AddDbContext<EasyCobDbContext>(options => options.UseInMemoryDatabase(database));
        return services.BuildServiceProvider();
    }

    private static async Task<(Tenant Tenant, Customer Customer, Subscription Subscription)> SeedAsync(
        ServiceProvider provider,
        DateOnly nextDueDate,
        string timeZone = "America/Sao_Paulo",
        SubscriptionStatus status = SubscriptionStatus.Active,
        DateOnly? endDate = null,
        bool archivedCustomer = false)
    {
        using var scope = provider.CreateScope();
        var tenant = new Tenant { Name = Guid.NewGuid().ToString(), TimeZone = timeZone };
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        db.Tenants.Add(tenant);
        var customer = new Customer { Name = "Cliente", ArchivedAt = archivedCustomer ? DateTimeOffset.UtcNow : null };
        db.Customers.Add(customer);
        var subscription = new Subscription
        {
            CustomerId = customer.Id,
            ProductId = Guid.NewGuid(),
            Description = "Mensalidade",
            Amount = 100m,
            DayOfMonth = nextDueDate.Day,
            NextDueDate = nextDueDate,
            EndDate = endDate,
            Status = status
        };
        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return (tenant, customer, subscription);
    }

    private static SubscriptionBiller CreateBiller(ServiceProvider provider) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<SubscriptionBiller>.Instance);

    private static async Task<(List<Charge> Charges, Subscription Subscription, int Audits)> LoadAsync(ServiceProvider provider, Tenant tenant, Guid subscriptionId)
    {
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var charges = await db.Charges.OrderBy(x => x.DueDate).ToListAsync();
        var subscription = await db.Subscriptions.SingleAsync(x => x.Id == subscriptionId);
        var audits = await db.AuditEvents.CountAsync(x => x.Action == "subscription.charge-generated" && x.EntityId == subscriptionId.ToString());
        return (charges, subscription, audits);
    }

    [Fact]
    public async Task Run_TwiceSameDay_CreatesOneChargePerCycle()
    {
        using var provider = CreateProvider();
        var (tenant, customer, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        using var biller = CreateBiller(provider);
        var now = new DateTimeOffset(2027, 1, 6, 12, 0, 0, TimeSpan.Zero);

        await biller.RunAsync(now);
        await biller.RunAsync(now);

        var (charges, loaded, audits) = await LoadAsync(provider, tenant, subscription.Id);
        var charge = Assert.Single(charges);
        Assert.Equal(new DateOnly(2027, 1, 10), charge.DueDate);
        Assert.Equal(new DateOnly(2027, 1, 10), charge.PeriodDate);
        Assert.Equal(subscription.Id, charge.SubscriptionId);
        Assert.Equal(customer.Id, charge.CustomerId);
        Assert.Equal(100m, charge.Amount);
        Assert.Equal(new DateOnly(2027, 2, 10), loaded.NextDueDate);
        Assert.Equal(SubscriptionStatus.Active, loaded.Status);
        Assert.Equal(1, audits);
    }

    [Fact]
    public async Task Run_PausedAndCancelled_CreatesNothing()
    {
        using var provider = CreateProvider();
        var paused = await SeedAsync(provider, new DateOnly(2027, 1, 10), status: SubscriptionStatus.Paused);
        var cancelled = await SeedAsync(provider, new DateOnly(2027, 1, 10), status: SubscriptionStatus.Cancelled);
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 1, 8, 12, 0, 0, TimeSpan.Zero));

        foreach (var seeded in new[] { paused, cancelled })
        {
            var (charges, loaded, audits) = await LoadAsync(provider, seeded.Tenant, seeded.Subscription.Id);
            Assert.Empty(charges);
            Assert.Equal(new DateOnly(2027, 1, 10), loaded.NextDueDate);
            Assert.Equal(seeded.Subscription.Status, loaded.Status);
            Assert.Equal(0, audits);
        }
    }

    [Fact]
    public async Task Run_MissedCycles_CreatesOneChargePerCycleWithOriginalDueDate()
    {
        using var provider = CreateProvider();
        var (tenant, _, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 4, 1, 12, 0, 0, TimeSpan.Zero));

        var (charges, loaded, audits) = await LoadAsync(provider, tenant, subscription.Id);
        Assert.Equal(
            [new DateOnly(2027, 1, 10), new DateOnly(2027, 2, 10), new DateOnly(2027, 3, 10)],
            charges.Select(x => x.DueDate).ToArray());
        Assert.Equal(charges.Select(x => x.DueDate), charges.Select(x => x.PeriodDate!.Value));
        Assert.Equal(new DateOnly(2027, 4, 10), loaded.NextDueDate);
        Assert.Equal(3, audits);
    }

    [Fact]
    public async Task Run_ArchivedCustomer_LeavesSubscriptionUntouched()
    {
        using var provider = CreateProvider();
        var (tenant, _, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10), archivedCustomer: true);
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 1, 8, 12, 0, 0, TimeSpan.Zero));

        var (charges, loaded, audits) = await LoadAsync(provider, tenant, subscription.Id);
        Assert.Empty(charges);
        Assert.Equal(new DateOnly(2027, 1, 10), loaded.NextDueDate);
        Assert.Equal(SubscriptionStatus.Active, loaded.Status);
        Assert.Equal(0, audits);
    }

    [Fact]
    public async Task Run_EndDatePassed_NoChargeAfterEndAndStatusFinished()
    {
        using var provider = CreateProvider();
        var (tenant, _, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10), endDate: new DateOnly(2027, 2, 15));
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 4, 1, 12, 0, 0, TimeSpan.Zero));

        var (charges, loaded, _) = await LoadAsync(provider, tenant, subscription.Id);
        Assert.Equal(
            [new DateOnly(2027, 1, 10), new DateOnly(2027, 2, 10)],
            charges.Select(x => x.DueDate).ToArray());
        Assert.Equal(SubscriptionStatus.Finished, loaded.Status);
        Assert.Equal(new DateOnly(2027, 3, 10), loaded.NextDueDate);
    }

    [Fact]
    public async Task Run_NextDueDateAfterEndDate_FinishesWithoutCharge()
    {
        using var provider = CreateProvider();
        var (tenant, _, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10), endDate: new DateOnly(2027, 1, 5));
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 1, 8, 12, 0, 0, TimeSpan.Zero));

        var (charges, loaded, audits) = await LoadAsync(provider, tenant, subscription.Id);
        Assert.Empty(charges);
        Assert.Equal(SubscriptionStatus.Finished, loaded.Status);
        Assert.Equal(0, audits);
    }

    [Fact]
    public async Task Run_InvalidTimeZoneInOneTenant_StillProcessesOthers()
    {
        using var provider = CreateProvider();
        var broken = await SeedAsync(provider, new DateOnly(2027, 1, 10), timeZone: "Zona/Inexistente");
        var healthy = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 1, 8, 12, 0, 0, TimeSpan.Zero));

        var (brokenCharges, _, _) = await LoadAsync(provider, broken.Tenant, broken.Subscription.Id);
        var (healthyCharges, _, _) = await LoadAsync(provider, healthy.Tenant, healthy.Subscription.Id);
        Assert.Empty(brokenCharges);
        Assert.Single(healthyCharges);
    }

    [Fact]
    public async Task Run_SaoPauloLateEvening_UsesTenantDate()
    {
        using var provider = CreateProvider();
        var early = await SeedAsync(provider, new DateOnly(2027, 1, 9));
        var late = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        using var biller = CreateBiller(provider);

        // 02:30Z de 05/01 = 23:30 de 04/01 em São Paulo: 09/01 já é emitível; 10/01 só a partir de 05/01.
        await biller.RunAsync(new DateTimeOffset(2027, 1, 5, 2, 30, 0, TimeSpan.Zero));

        var (earlyCharges, _, _) = await LoadAsync(provider, early.Tenant, early.Subscription.Id);
        var (lateCharges, lateLoaded, _) = await LoadAsync(provider, late.Tenant, late.Subscription.Id);
        Assert.Single(earlyCharges);
        Assert.Empty(lateCharges);
        Assert.Equal(new DateOnly(2027, 1, 10), lateLoaded.NextDueDate);

        // Na hora seguinte já é 05/01 em São Paulo.
        await biller.RunAsync(new DateTimeOffset(2027, 1, 5, 3, 30, 0, TimeSpan.Zero));
        (lateCharges, _, _) = await LoadAsync(provider, late.Tenant, late.Subscription.Id);
        Assert.Single(lateCharges);
    }

    [Fact]
    public async Task Run_DifferentTenants_ProcessesEachInOwnScope()
    {
        using var provider = CreateProvider();
        var first = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        var second = await SeedAsync(provider, new DateOnly(2027, 1, 12), timeZone: "UTC");
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 1, 8, 12, 0, 0, TimeSpan.Zero));

        foreach (var seeded in new[] { first, second })
        {
            var (charges, loaded, audits) = await LoadAsync(provider, seeded.Tenant, seeded.Subscription.Id);
            var charge = Assert.Single(charges);
            Assert.Equal(seeded.Tenant.Id, charge.TenantId);
            Assert.Equal(seeded.Customer.Id, charge.CustomerId);
            Assert.Equal(seeded.Subscription.NextDueDate.AddMonths(1), loaded.NextDueDate);
            Assert.Equal(1, audits);
        }
    }

    private static async Task<MessageTemplate> SeedMessagingAsync(ServiceProvider provider, Tenant tenant, Customer customer, int? ruleDaysOffset = null)
    {
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        db.Contacts.Add(new Contact
        {
            CustomerId = customer.Id,
            Phone = "+5511999990000",
            WhatsAppOptIn = true,
            ConsentAt = DateTimeOffset.UtcNow
        });
        var template = new MessageTemplate { Name = "Lembrete", MetaTemplateId = "lembrete", Language = "pt_BR" };
        db.MessageTemplates.Add(template);
        if (ruleDaysOffset is { } offset)
            db.CollectionRules.Add(new CollectionRule { MessageTemplateId = template.Id, Name = "Régua", DaysOffset = offset });
        await db.SaveChangesAsync();
        return template;
    }

    [Fact]
    public async Task Run_MissedCyclesWithoutConversation_CreatesSingleConversation()
    {
        using var provider = CreateProvider();
        var (tenant, customer, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        await SeedMessagingAsync(provider, tenant, customer);
        using var biller = CreateBiller(provider);

        await biller.RunAsync(new DateTimeOffset(2027, 4, 1, 12, 0, 0, TimeSpan.Zero));

        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        Assert.Equal(3, await db.Charges.CountAsync(x => x.SubscriptionId == subscription.Id));
        Assert.Equal(1, await db.Conversations.CountAsync(x => x.CustomerId == customer.Id));
    }

    [Fact]
    public async Task Run_WithCollectionRule_SchedulesMessageAndPublishesOutboxWithSubscription()
    {
        using var provider = CreateProvider();
        var (tenant, customer, subscription) = await SeedAsync(provider, new DateOnly(2027, 1, 10));
        var template = await SeedMessagingAsync(provider, tenant, customer, ruleDaysOffset: -3);
        using var biller = CreateBiller(provider);
        var now = new DateTimeOffset(2027, 1, 6, 12, 0, 0, TimeSpan.Zero);

        await biller.RunAsync(now);

        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var charge = await db.Charges.SingleAsync(x => x.SubscriptionId == subscription.Id);
        var message = await db.Messages.SingleAsync(x => x.ChargeId == charge.Id);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        // Vencimento 10/01 com régua -3: 07/01 às 09:00 locais, depois de "now" (06/01).
        Assert.Equal(CollectionSchedule.ScheduledAt(charge.DueDate, -3, zone), message.ScheduledAt);
        Assert.True(message.ScheduledAt > now);
        Assert.Equal(MessageStatus.Pending, message.Status);
        Assert.Equal(template.Id, message.MessageTemplateId);

        var outbox = await db.OutboxMessages.SingleAsync(x => x.Type == "billing.charge-created.v1");
        using var payload = System.Text.Json.JsonDocument.Parse(outbox.Payload);
        var subscriptionId = payload.RootElement.EnumerateObject()
            .Single(x => string.Equals(x.Name, "subscriptionId", StringComparison.OrdinalIgnoreCase)).Value.GetGuid();
        Assert.Equal(subscription.Id, subscriptionId);
    }
}
