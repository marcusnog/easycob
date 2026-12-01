using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Modules.Messaging;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyCob.IntegrationTests;

/// <summary>
/// Caracteriza o POST /charges: deve permanecer igual antes e depois da extração para o ChargeIssuer.
/// </summary>
[Collection(ApiTestCollection.Name)]
public sealed class ChargeIssuerCharacterizationTests : IClassFixture<EasyCobApiFactory>
{
    private readonly EasyCobApiFactory factory;

    public ChargeIssuerCharacterizationTests(EasyCobApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task ChargeCreate_InstallmentsWithOptInCustomer_StagesInstallmentsMessagesAndOutboxEvent()
    {
        var tenantId = Guid.NewGuid();
        Guid customerId, ruleId;
        using (var scope = ScopeFor(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Caracterização", TimeZone = "America/Sao_Paulo" });
            var customer = new Customer { Name = "Cliente" };
            db.Customers.Add(customer);
            db.Contacts.Add(new Contact { CustomerId = customer.Id, Phone = "5511977770000", WhatsAppOptIn = true });
            var template = new MessageTemplate { Name = "lembrete", MetaTemplateId = "lembrete", Language = "pt_BR" };
            db.MessageTemplates.Add(template);
            var rule = new CollectionRule { Name = "D-3", MessageTemplateId = template.Id, DaysOffset = -3 };
            db.CollectionRules.Add(rule);
            await db.SaveChangesAsync();
            (customerId, ruleId) = (customer.Id, rule.Id);
        }
        var firstDue = new DateOnly(DateTime.UtcNow.Year + 1, 1, 10);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");

        var response = await client.PostAsJsonAsync("/charges", new
        {
            customerId,
            description = "  Mensalidade  ",
            amount = 100m,
            firstDueDate = firstDue.ToString("yyyy-MM-dd"),
            installments = 3
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var chargeId = (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal($"/charges/{chargeId}", response.Headers.Location!.OriginalString);

        using var verify = ScopeFor(tenantId);
        var verifyDb = verify.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var charge = await verifyDb.Charges.SingleAsync(x => x.Id == chargeId);
        Assert.Equal("Mensalidade", charge.Description);
        Assert.Equal(100m, charge.Amount);
        Assert.Equal(firstDue, charge.DueDate);
        Assert.Null(charge.SubscriptionId);
        Assert.Null(charge.PeriodDate);

        var installments = await verifyDb.Installments.Where(x => x.ChargeId == chargeId).OrderBy(x => x.Number).ToListAsync();
        Assert.Equal(3, installments.Count);
        Assert.Equal(100m, installments.Sum(x => x.Amount));

        var messages = await verifyDb.Messages.Where(x => x.ChargeId == chargeId).ToListAsync();
        Assert.Equal(3, messages.Count);
        Assert.Equal(installments.Select(x => x.Id).Order(), messages.Select(x => x.InstallmentId!.Value).Order());
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        Assert.All(messages, m =>
        {
            Assert.Equal(MessageOrigin.Rule, m.Origin);
            Assert.Equal(ruleId, m.CollectionRuleId);
            Assert.Equal("5511977770000", m.Recipient);
            var installment = installments.Single(i => i.Id == m.InstallmentId);
            Assert.Equal(CollectionSchedule.ScheduledAt(installment.DueDate, -3, zone), m.ScheduledAt);
        });
        Assert.Single(await verifyDb.Conversations.Where(x => x.CustomerId == customerId).ToListAsync());

        var outbox = await verifyDb.OutboxMessages.Where(x => x.Type == "billing.charge-created.v1").ToListAsync();
        var evt = Assert.Single(outbox);
        using var payload = JsonDocument.Parse(evt.Payload);
        var root = payload.RootElement;
        Assert.Equal(chargeId, root.GetProperty("Id").GetGuid());
        Assert.Equal(customerId, root.GetProperty("CustomerId").GetGuid());
        Assert.Equal(100m, root.GetProperty("Amount").GetDecimal());
        Assert.Equal(firstDue.ToString("yyyy-MM-dd"), root.GetProperty("DueDate").GetString());
        Assert.Single(await verifyDb.AuditEvents.Where(x => x.Action == "charge.created" && x.EntityId == chargeId.ToString()).ToListAsync());
    }

    private IServiceScope ScopeFor(Guid tenantId)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
        return scope;
    }

    private sealed record IdResponse(Guid Id);
}
