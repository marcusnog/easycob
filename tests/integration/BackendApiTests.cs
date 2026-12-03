using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text;
using System.Security.Cryptography;
using EasyCob.Core.Modules.Audit;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Customers;
using EasyCob.Core.Tenancy;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EasyCob.IntegrationTests;

[Collection("API")]
public sealed class BackendApiTests : IClassFixture<EasyCobApiFactory>
{
    private readonly EasyCobApiFactory factory;

    public BackendApiTests(EasyCobApiFactory factory) => this.factory = factory;

    private async Task<Guid> PortfolioForAsync(Guid tenantId)
    {
        using var scope = ScopeFor(tenantId);
        return await CustomerTestData.PortfolioAsync(scope.ServiceProvider.GetRequiredService<EasyCobDbContext>(), tenantId);
    }

    [Fact]
    public async Task Subscription_ContractPriceAndMonthlyCharges_PreserveHistory()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Alfa", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var productData = new { name = "Serviço", description = "Mensal", defaultPriceCents = 15000, active = true, periodicity = "monthly" };
        var product = await client.PostAsJsonAsync("/products", productData);
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var productId = (await product.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var subscription = await client.PostAsJsonAsync($"/customers/{customerId}/subscriptions", new { productId, priceCents = 12000, startDate = "2027-01-01", firstDueDate = "2027-01-31", referenceDay = 31 });
        Assert.Equal(HttpStatusCode.Created, subscription.StatusCode);
        var subscriptionId = (await subscription.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/products/{productId}", new { name = "Serviço", description = "Mensal", defaultPriceCents = 16000, active = false, periodicity = "monthly" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/customers/{customerId}/subscriptions", new { productId, priceCents = 12000, startDate = "2027-01-01", firstDueDate = "2027-01-31", referenceDay = 31 })).StatusCode);
        var january = new { competence = "2027-01" };
        var first = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var repeat = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(firstBody.GetProperty("id").GetGuid(), (await repeat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        var february = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-02" });
        var februaryBody = await february.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(12000, februaryBody.GetProperty("priceCents").GetInt32());
        Assert.Equal("2027-02-28", februaryBody.GetProperty("dueDate").GetString());
        var march = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges/preview", new { competence = "2027-03" });
        Assert.Equal("2027-03-31", (await march.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("dueDate").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2026-12" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/end", new { effectiveDate = "2027-03-31" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", new { competence = "2027-03" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january)).StatusCode);
        var history = await client.GetFromJsonAsync<JsonElement[]>($"/charges?customerId={customerId}&subscriptionId={subscriptionId}&status=0");
        Assert.Equal(2, history!.Length);
        Assert.All(history, x => Assert.Equal(subscriptionId, x.GetProperty("subscriptionId").GetGuid()));
        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.SecondTenant.ToString());
        other.DefaultRequestHeaders.Add("X-Role", "Finance");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/products/{productId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january)).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement[]>($"/charges?customerId={customerId}&subscriptionId={subscriptionId}"))!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonthlyCharge_ArchivedOrAnonymizedCustomer_DoesNotCreateNewCharge(bool anonymize)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Owner");
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Cliente arquivado", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var product = await client.PostAsJsonAsync("/products", new { name = "Produto", defaultPriceCents = 12000, active = true, periodicity = "monthly" });
        var productId = (await product.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var subscription = await client.PostAsJsonAsync($"/customers/{customerId}/subscriptions", new { productId, priceCents = 12000, startDate = "2027-01-01", firstDueDate = "2027-01-31", referenceDay = 31 });
        var subscriptionId = (await subscription.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var january = new { competence = "2027-01" };
        var first = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january);
        var chargeId = (await first.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        if (!anonymize)
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/customers/{customerId}")).StatusCode);
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/charges/{chargeId}/cancel", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/customers/{customerId}/anonymize", null)).StatusCode);
        }
        var february = new { competence = "2027-02" };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges/preview", february)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", february)).StatusCode);
        var repeat = await client.PostAsJsonAsync($"/subscriptions/{subscriptionId}/monthly-charges", january);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(chargeId, (await repeat.Content.ReadFromJsonAsync<IdResponse>())!.Id);
    }

    [Fact]
    public async Task Subscription_LastSupportedYear_ReturnsNextDueDate()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Futuro", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var product = await client.PostAsJsonAsync("/products", new { name = "Futuro", defaultPriceCents = 100, active = true, periodicity = "monthly" });
        var productId = (await product.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var subscription = await client.PostAsJsonAsync($"/customers/{customerId}/subscriptions", new { productId, priceCents = 100, startDate = "9999-03-01", firstDueDate = "9999-03-31", referenceDay = 31 });
        var subscriptionId = (await subscription.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var detail = await client.GetFromJsonAsync<JsonElement>($"/subscriptions/{subscriptionId}");
        Assert.Equal("9999-03-31", detail.GetProperty("nextDueDate").GetString());
    }

    [Fact]
    public async Task SearchAndHistory_FilterBeforePagination_FindLaterRecords()
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        using (var scope = ScopeFor(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Paginação" });
            for (var i = 0; i < 51; i++)
            {
                var customer = new Customer { Name = $"Pessoa {i:D2}" };
                db.Customers.Add(customer);
                db.Charges.Add(new Charge { CustomerId = customer.Id, Description = "Avulsa", Amount = 1, DueDate = new DateOnly(2026, 1, 1) });
            }
            db.Customers.Add(new Customer { Id = customerId, Name = "Z Alvo", Document = "123456789" });
            db.Charges.Add(new Charge { CustomerId = customerId, Description = "Alvo", Amount = 1, DueDate = new DateOnly(2027, 1, 1) });
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Viewer");
        var customers = await client.GetFromJsonAsync<CustomerResponse[]>("/customers?search=123.456.789");
        Assert.Equal(customerId, Assert.Single(customers!).Id);
        var charges = await client.GetFromJsonAsync<JsonElement[]>($"/charges?customerId={customerId}");
        Assert.Equal(customerId, Assert.Single(charges!).GetProperty("customerId").GetGuid());
    }

    [Fact]
    public async Task Customer_NormalizedDocumentAndSearch_UsesTenantScope()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var document = CustomerTestData.Document();
        var portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant);
        var create = await client.PostAsJsonAsync("/customers", new { name = "Cliente normalizado", document = document.Insert(4, "."), portfolioId });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/customers", new { name = "Duplicado", document, portfolioId })).StatusCode);
        var found = await client.GetFromJsonAsync<CustomerResponse[]>($"/customers?search={document}");
        Assert.Single(found!);
        var otherTenant = Guid.NewGuid();
        using (var scope = ScopeFor(otherTenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(new Tenant { Id = otherTenant, Name = "Outra empresa" });
            await db.SaveChangesAsync();
        }
        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Tenant-Id", otherTenant.ToString());
        other.DefaultRequestHeaders.Add("X-Role", "Finance");
        Assert.Empty((await other.GetFromJsonAsync<CustomerResponse[]>($"/customers?search={document}"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/customers/{id}", new { name = "Não autorizado", document })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync("/customers", new { name = "Outra empresa", document, portfolioId = await PortfolioForAsync(otherTenant) })).StatusCode);
    }

    [Fact]
    public async Task CustomerAndCharge_ValidRequests_PersistCompleteFlow()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");

        var customerResponse = await client.PostAsJsonAsync("/customers", new { name = "Maria", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        Assert.Equal(HttpStatusCode.Created, customerResponse.StatusCode);
        var customerId = (await customerResponse.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var chargeResponse = await client.PostAsJsonAsync("/charges", new
        {
            customerId,
            description = "Mensalidade",
            amount = 100m,
            firstDueDate = "2026-08-10",
            installments = 3
        });
        Assert.Equal(HttpStatusCode.Created, chargeResponse.StatusCode);
        var chargeId = (await chargeResponse.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var detail = await client.GetFromJsonAsync<ChargeResponse>($"/charges/{chargeId}");
        Assert.Equal(3, detail!.Installments.Length);
        Assert.Equal(100m, detail.Installments.Sum(x => x.Amount));
    }

    [Fact]
    public async Task Customers_DifferentTenant_DoesNotLeak()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.SecondTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Viewer");

        var customers = await client.GetFromJsonAsync<CustomerResponse[]>("/customers");

        Assert.Empty(customers!);
    }

    [Fact]
    public async Task CustomerCreate_Viewer_IsForbidden()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Viewer");

        var response = await client.PostAsJsonAsync("/customers", new { name = "Bloqueado" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PrivateEndpoint_AnonymousUser_IsUnauthorized()
    {
        var response = await factory.CreateClient().GetAsync("/customers");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Payment_RepeatedExternalId_IsRejectedAndChargeIsPaidOnce()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var document = CustomerTestData.Document();
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Pagamento", document, portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var charge = await client.PostAsJsonAsync("/charges", new
        {
            customerId,
            description = "Quitação",
            amount = 25m,
            firstDueDate = "2026-08-10",
            installments = 1
        });
        var chargeId = (await charge.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var payment = new { amount = 25m, paidAt = DateTimeOffset.UtcNow.AddYears(-1), externalId = Guid.NewGuid().ToString("N") };
        var registeredAfter = DateTimeOffset.UtcNow;

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/charges/{chargeId}/payments", payment)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/charges/{chargeId}/payments", payment)).StatusCode);
        var detail = await client.GetFromJsonAsync<ChargeStatusResponse>($"/charges/{chargeId}");
        Assert.Equal(3, detail!.Status);
        Assert.InRange(Assert.Single(detail.Payments).PaidAt, registeredAfter, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Payment_PartialThenRemaining_UpdatesBalanceAndSettlesCharge()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Baixa manual", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var charge = await client.PostAsJsonAsync("/charges", new { customerId, description = "Pagamento parcial", amount = 100m, firstDueDate = "2026-08-10", installments = 1 });
        var chargeId = (await charge.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var path = $"/charges/{chargeId}/payments";

        client.DefaultRequestHeaders.Remove("X-Role");
        client.DefaultRequestHeaders.Add("X-Role", "Collector");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, new { amount = 30m, paidAt = DateTimeOffset.UtcNow })).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Role");
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var registeredAfter = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(path, new { amount = 30m })).StatusCode);
        var partial = await client.GetFromJsonAsync<ChargeStatusResponse>($"/charges/{chargeId}");
        Assert.Equal(2, partial!.Status);
        Assert.Equal(30m, Assert.Single(partial.Payments).Amount);
        Assert.InRange(partial.Payments[0].PaidAt, registeredAfter, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, new { amount = 71m, paidAt = DateTimeOffset.UtcNow })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(path, new { amount = 70m, paidAt = DateTimeOffset.UtcNow })).StatusCode);
        var settled = await client.GetFromJsonAsync<ChargeStatusResponse>($"/charges/{chargeId}");
        Assert.Equal(3, settled!.Status);
        Assert.Equal(100m, settled.Payments.Sum(x => x.Amount));
        Assert.Equal(2, settled.Payments.Length);
    }

    [Fact]
    public async Task Contact_FinanceCreatesAndRevokesWhatsAppConsent()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var customer = await client.PostAsJsonAsync("/customers", new { name = "Contato", document = CustomerTestData.Document(), portfolioId = await PortfolioForAsync(EasyCobApiFactory.FirstTenant) });
        var customerId = (await customer.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var created = await client.PostAsJsonAsync($"/customers/{customerId}/contacts", new { phone = "(11) 99999-8888", whatsAppOptIn = true });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var contactId = (await created.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var optedIn = await client.GetFromJsonAsync<CustomerDetailResponse>($"/customers/{customerId}");
        var contact = Assert.Single(optedIn!.Contacts);
        Assert.Equal("+5511999998888", contact.Phone);
        Assert.True(contact.WhatsAppOptIn);
        Assert.NotNull(contact.ConsentAt);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/customers/{customerId}/contacts/{contactId}/consent", new { optIn = false })).StatusCode);
        var optedOut = await client.GetFromJsonAsync<CustomerDetailResponse>($"/customers/{customerId}");
        contact = Assert.Single(optedOut!.Contacts);
        Assert.False(contact.WhatsAppOptIn);
        Assert.NotNull(contact.OptOutAt);
    }

    [Fact]
    public async Task AuditEvents_AdminCanReadAndViewerIsForbidden()
    {
        var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        admin.DefaultRequestHeaders.Add("X-Role", "Admin");
        var events = (await admin.GetFromJsonAsync<AuditResponse[]>("/audit-events"))!;

        Assert.NotEmpty(events);
        Assert.Equal(events.OrderByDescending(x => x.OccurredAt), events);

        var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        viewer.DefaultRequestHeaders.Add("X-Role", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/audit-events")).StatusCode);
    }

    [Fact]
    public async Task CollectionRule_AdminCreatesAndDeactivatesRule()
    {
        var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        admin.DefaultRequestHeaders.Add("X-Role", "Admin");
        var name = $"Template {Guid.NewGuid():N}";
        var template = await admin.PostAsJsonAsync("/message-templates", new { name, metaTemplateId = "lembrete_teste", language = "pt_BR" });
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        var templateId = (await template.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        var rule = await admin.PostAsJsonAsync("/collection-rules", new { name = "Três dias antes", messageTemplateId = templateId, daysOffset = -3 });
        Assert.Equal(HttpStatusCode.Created, rule.StatusCode);
        var ruleId = (await rule.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/collection-rules/{ruleId}/active", new { active = false })).StatusCode);
        var rules = (await admin.GetFromJsonAsync<RuleResponse[]>("/collection-rules"))!;
        Assert.False(Assert.Single(rules, x => x.Id == ruleId).Active);

        var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        viewer.DefaultRequestHeaders.Add("X-Role", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/message-templates", new { name, metaTemplateId = "x", language = "pt_BR" })).StatusCode);
    }

    private HttpClient AdminClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Admin");
        return client;
    }

    [Fact]
    public async Task MessageTemplate_WithFields_PersistsParametersAndPreview()
    {
        var admin = AdminClient();
        var name = $"Template {Guid.NewGuid():N}";
        var created = await admin.PostAsJsonAsync("/message-templates", new
        {
            name,
            metaTemplateId = "cobranca_teste",
            language = "pt_BR",
            parameters = new[] { "cliente.nome", "parcela.valor" },
            bodyPreview = "Olá {{1}}, {{2}}"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var list = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/message-templates");
        var item = list.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal(new[] { "cliente.nome", "parcela.valor" }, item.GetProperty("parameters").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal("Olá {{1}}, {{2}}", item.GetProperty("bodyPreview").GetString());
    }

    [Fact]
    public async Task MessageTemplate_UnknownField_IsBadRequest()
    {
        var response = await AdminClient().PostAsJsonAsync("/message-templates", new
        {
            name = $"Template {Guid.NewGuid():N}",
            metaTemplateId = "cobranca_teste",
            language = "pt_BR",
            parameters = new[] { "cliente.cpf" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MessageTemplate_NullField_IsBadRequest()
    {
        var content = new StringContent(
            $$"""{"name":"Template {{Guid.NewGuid():N}}","metaTemplateId":"cobranca_teste","language":"pt_BR","parameters":[null]}""",
            System.Text.Encoding.UTF8, "application/json");
        var response = await AdminClient().PostAsync("/message-templates", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MessageTemplate_FieldsCatalog_ReturnsEightFields()
    {
        var fields = await AdminClient().GetFromJsonAsync<string[]>("/message-templates/fields");
        Assert.Equal(8, fields!.Length);
        Assert.Contains("cliente.nome", fields);
    }

    [Fact]
    public async Task ChargeCreate_ThreeInstallmentsOneRule_SchedulesOneMessagePerInstallment()
    {
        var (customerId, ruleId) = await SeedCustomerWithRuleAsync();
        var firstDue = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);

        var chargeId = await CreateChargeAsync(customerId, firstDue, 3);

        var messages = await MessagesForAsync(chargeId, ruleId);
        Assert.Equal(3, messages.Count);
        Assert.Equal(3, messages.Select(x => x.InstallmentId).Distinct().Count());
        Assert.All(messages, x =>
        {
            Assert.Equal(EasyCob.Core.Modules.Messaging.MessageOrigin.Rule, x.Origin);
            Assert.Equal(ruleId, x.CollectionRuleId);
            Assert.NotNull(x.InstallmentId);
        });
    }

    [Fact]
    public async Task ChargeCreate_PastSchedule_IsNotCreated()
    {
        var (customerId, ruleId) = await SeedCustomerWithRuleAsync();
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);

        var chargeId = await CreateChargeAsync(customerId, yesterday, 2);

        var messages = await MessagesForAsync(chargeId, ruleId);
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = EasyCobApiFactory.FirstTenant;
        var firstInstallmentId = await scope.ServiceProvider.GetRequiredService<EasyCobDbContext>().Installments
            .Where(x => x.ChargeId == chargeId && x.Number == 1).Select(x => x.Id).SingleAsync();
        Assert.DoesNotContain(messages, x => x.InstallmentId == firstInstallmentId);
        Assert.Single(messages);
    }

    [Fact]
    public async Task ChargeCreate_TenantTimeZone_SchedulesNineLocal()
    {
        // Tenant próprio: o fuso não depende da ordem dos testes que alteram tenants compartilhados.
        var tenantId = Guid.NewGuid();
        using (var scope = ScopeFor(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Fuso São Paulo", TimeZone = "America/Sao_Paulo" });
            await db.SaveChangesAsync();
        }
        var (customerId, ruleId) = await SeedCustomerWithRuleAsync(tenantId);
        var due = new DateOnly(DateTime.UtcNow.Year + 1, 1, 10);

        var chargeId = await CreateChargeAsync(customerId, due, 3, tenantId);

        var messages = await MessagesForAsync(chargeId, ruleId, tenantId);
        Assert.Equal(3, messages.Count);
        Guid firstInstallmentId;
        using (var scope = ScopeFor(tenantId))
        {
            firstInstallmentId = await scope.ServiceProvider.GetRequiredService<EasyCobDbContext>().Installments
                .Where(x => x.ChargeId == chargeId && x.Number == 1).Select(x => x.Id).SingleAsync();
        }
        var first = Assert.Single(messages, x => x.InstallmentId == firstInstallmentId);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        Assert.Equal(EasyCob.Core.Modules.Messaging.CollectionSchedule.ScheduledAt(due, -3, zone), first.ScheduledAt);
        Assert.Equal(new DateTimeOffset(due.Year, 1, 7, 12, 0, 0, TimeSpan.Zero), first.ScheduledAt);
    }

    [Fact]
    public async Task ChargeCreate_ContactWithOptOut_DoesNotScheduleForCustomer()
    {
        Guid customerId, ruleId;
        using (var scope = ScopeFor(EasyCobApiFactory.FirstTenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            await EnsureTimeZoneAsync(db, EasyCobApiFactory.FirstTenant, "America/Sao_Paulo");
            var customer = new EasyCob.Core.Modules.Customers.Customer { Name = "Destinatário", PortfolioId = await CustomerTestData.PortfolioAsync(db, EasyCobApiFactory.FirstTenant) };
            db.Customers.Add(customer);
            var revoked = new EasyCob.Core.Modules.Customers.Contact { CustomerId = customer.Id, Phone = "5511900000001", WhatsAppOptIn = true, OptOutAt = DateTimeOffset.UtcNow.AddDays(-1) };
            var eligible = new EasyCob.Core.Modules.Customers.Contact { CustomerId = customer.Id, Phone = "5511900000002", WhatsAppOptIn = true };
            // Mesma ordem de MessageRecipient (por Id): o contato revogado vem primeiro.
            if (revoked.Id.CompareTo(eligible.Id) > 0) (revoked.Id, eligible.Id) = (eligible.Id, revoked.Id);
            db.Contacts.AddRange(revoked, eligible);
            var template = new EasyCob.Core.Modules.Messaging.MessageTemplate { Name = "lembrete", MetaTemplateId = "lembrete", Language = "pt_BR" };
            db.MessageTemplates.Add(template);
            var rule = new EasyCob.Core.Modules.Messaging.CollectionRule { Name = "D-3", MessageTemplateId = template.Id, DaysOffset = -3 };
            db.CollectionRules.Add(rule);
            await db.SaveChangesAsync();
            (customerId, ruleId) = (customer.Id, rule.Id);
        }

        var chargeId = await CreateChargeAsync(customerId, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), 2);

        var messages = await MessagesForAsync(chargeId, ruleId);
        Assert.Empty(messages);
    }

    private static async Task EnsureTimeZoneAsync(EasyCobDbContext db, Guid tenantId, string timeZone)
    {
        var tenant = await db.Tenants.SingleAsync(x => x.Id == tenantId);
        tenant.TimeZone = timeZone;
    }

    private async Task<(Guid CustomerId, Guid RuleId)> SeedCustomerWithRuleAsync(Guid? tenantId = null)
    {
        using var scope = ScopeFor(tenantId ?? EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        // Os testes da régua dependem do fuso: fixa explicitamente em vez de herdar o estado compartilhado.
        await EnsureTimeZoneAsync(db, tenantId ?? EasyCobApiFactory.FirstTenant, "America/Sao_Paulo");
        var customer = new EasyCob.Core.Modules.Customers.Customer { Name = "Régua", PortfolioId = await CustomerTestData.PortfolioAsync(db, tenantId ?? EasyCobApiFactory.FirstTenant) };
        db.Customers.Add(customer);
        db.Contacts.Add(new EasyCob.Core.Modules.Customers.Contact { CustomerId = customer.Id, Phone = "5511999990000", WhatsAppOptIn = true });
        var template = new EasyCob.Core.Modules.Messaging.MessageTemplate { Name = "lembrete", MetaTemplateId = "lembrete", Language = "pt_BR" };
        db.MessageTemplates.Add(template);
        var rule = new EasyCob.Core.Modules.Messaging.CollectionRule { Name = "D-3", MessageTemplateId = template.Id, DaysOffset = -3 };
        db.CollectionRules.Add(rule);
        await db.SaveChangesAsync();
        return (customer.Id, rule.Id);
    }

    private async Task<Guid> CreateChargeAsync(Guid customerId, DateOnly firstDueDate, int installments, Guid? tenantId = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", (tenantId ?? EasyCobApiFactory.FirstTenant).ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Finance");
        var response = await client.PostAsJsonAsync("/charges", new
        {
            customerId,
            description = "Régua",
            amount = 90m,
            firstDueDate = firstDueDate.ToString("yyyy-MM-dd"),
            installments
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
    }

    private async Task<List<EasyCob.Core.Modules.Messaging.Message>> MessagesForAsync(Guid chargeId, Guid ruleId, Guid? tenantId = null)
    {
        using var scope = ScopeFor(tenantId ?? EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        return await db.Messages.Where(x => x.ChargeId == chargeId && x.CollectionRuleId == ruleId).ToListAsync();
    }

    [Fact]
    public async Task ManualMessage_EligibleCharge_SchedulesNowWithManualOrigin()
    {
        var seed = await SeedManualAsync();
        var before = DateTimeOffset.UtcNow;

        var response = await ClientAs("Finance").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        using var scope = ScopeFor(EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var message = await db.Messages.SingleAsync(x => x.Id == id);
        Assert.Equal(EasyCob.Core.Modules.Messaging.MessageOrigin.Manual, message.Origin);
        Assert.Equal(EasyCob.Core.Modules.Messaging.MessageStatus.Pending, message.Status);
        Assert.Equal(seed.ChargeId, message.ChargeId);
        Assert.Equal(seed.Installments[0], message.InstallmentId);
        Assert.Equal("5511988880000", message.Recipient);
        var customerId = await db.Charges.Where(x => x.Id == seed.ChargeId).Select(x => x.CustomerId).SingleAsync();
        var history = await ClientAs("Finance").GetFromJsonAsync<JsonElement[]>($"/messages?customerId={customerId}");
        Assert.Contains(history!, x => x.GetProperty("id").GetGuid() == id);
        Assert.True(message.ScheduledAt >= before.AddSeconds(-1) && message.ScheduledAt <= DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.True(await db.AuditEvents.AnyAsync(x => x.Action == "message.manual-sent" && x.EntityId == id.ToString()));
    }

    [Fact]
    public async Task ManualMessage_RepeatedWithin24h_IsConflict()
    {
        var seed = await SeedManualAsync();
        var client = ClientAs("Finance");
        var body = new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId };

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/messages/manual", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/messages/manual", body)).StatusCode);
    }

    [Fact]
    public async Task ManualMessage_SameIdempotencyKey_ReturnsSameMessage()
    {
        var seed = await SeedManualAsync();
        var key = Guid.NewGuid().ToString("N");
        var body = new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId };
        async Task<HttpResponseMessage> Send()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/messages/manual") { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", key);
            return await ClientAs("Admin").SendAsync(request);
        }

        var first = await Send();
        var second = await Send();

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var firstId = (await first.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal(firstId, (await second.Content.ReadFromJsonAsync<IdResponse>())!.Id);
        using var scope = ScopeFor(EasyCobApiFactory.FirstTenant);
        var verifyDb = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        Assert.Equal(1, await verifyDb.Messages.CountAsync(x => x.IdempotencyKey == key));
        var messageId = firstId.ToString();
        Assert.Equal(1, await verifyDb.AuditEvents.CountAsync(x => x.Action == "message.manual-sent" && x.EntityId == messageId));
    }

    [Fact]
    public async Task ManualMessage_InstallmentFromOtherCharge_IsBadRequest()
    {
        var seed = await SeedManualAsync();
        var other = await SeedManualAsync();

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual",
            new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId, installmentId = other.Installments[0] });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("installmentId", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ManualMessage_ContactWithoutOptIn_IsUnprocessable()
    {
        var seed = await SeedManualAsync(optIn: false);

        var response = await ClientAs("Owner").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("no-opt-in", (await response.Content.ReadFromJsonAsync<ReasonResponse>())!.Reason);
    }

    [Fact]
    public async Task ManualMessage_LegacyChargeWithoutInstallments_IgnoresOtherCharges()
    {
        var first = await SeedManualAsync(legacy: true);
        var second = await SeedManualAsync(legacy: true);
        var client = ClientAs("Admin");

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/messages/manual", new { chargeId = first.ChargeId, messageTemplateId = first.TemplateId })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/messages/manual", new { chargeId = second.ChargeId, messageTemplateId = second.TemplateId })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/messages/manual", new { chargeId = first.ChargeId, messageTemplateId = first.TemplateId })).StatusCode);
    }

    [Fact]
    public async Task ManualMessage_SentMoreThan24hAgo_IsAccepted()
    {
        var seed = await SeedManualAsync();
        using (var scope = ScopeFor(EasyCobApiFactory.FirstTenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Messages.Add(new EasyCob.Core.Modules.Messaging.Message
            {
                ConversationId = Guid.NewGuid(),
                ChargeId = seed.ChargeId,
                InstallmentId = seed.Installments[0],
                MessageTemplateId = seed.TemplateId,
                Recipient = "5511988880000",
                Status = EasyCob.Core.Modules.Messaging.MessageStatus.Sent,
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-26),
                SentAt = DateTimeOffset.UtcNow.AddHours(-25)
            });
            await db.SaveChangesAsync();
        }

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task ManualMessage_FutureRulePending_IsAccepted()
    {
        var seed = await SeedManualAsync();
        await AddRulePendingAsync(seed, DateTimeOffset.UtcNow.AddDays(5));

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task ManualMessage_RulePendingWithin24h_IsConflict()
    {
        var seed = await SeedManualAsync();
        await AddRulePendingAsync(seed, DateTimeOffset.UtcNow.AddHours(2));

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    private async Task AddRulePendingAsync((Guid ChargeId, Guid TemplateId, Guid[] Installments) seed, DateTimeOffset scheduledAt)
    {
        using var scope = ScopeFor(EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        db.Messages.Add(new EasyCob.Core.Modules.Messaging.Message
        {
            ConversationId = Guid.NewGuid(),
            ChargeId = seed.ChargeId,
            InstallmentId = seed.Installments[0],
            CollectionRuleId = Guid.NewGuid(),
            Origin = EasyCob.Core.Modules.Messaging.MessageOrigin.Rule,
            MessageTemplateId = seed.TemplateId,
            Recipient = "5511988880000",
            ScheduledAt = scheduledAt
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ManualMessage_ContactOptedOut_IsUnprocessable()
    {
        var seed = await SeedManualAsync(optedOut: true);

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("opt-out", (await response.Content.ReadFromJsonAsync<ReasonResponse>())!.Reason);
    }

    [Fact]
    public async Task ManualMessage_IdempotencyKeyTooLong_IsBadRequest()
    {
        var seed = await SeedManualAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/messages/manual")
        {
            Content = JsonContent.Create(new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId })
        };
        request.Headers.Add("Idempotency-Key", new string('k', 65));

        var response = await ClientAs("Admin").SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ManualMessage_PaidInstallment_IsUnprocessable()
    {
        var seed = await SeedManualAsync(firstPaid: true);

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/manual",
            new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId, installmentId = seed.Installments[0] });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("installment-paid", (await response.Content.ReadFromJsonAsync<ReasonResponse>())!.Reason);
    }

    [Fact]
    public async Task ManualMessage_Viewer_IsForbidden()
    {
        var seed = await SeedManualAsync();

        var response = await ClientAs("Viewer").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task MessagePreview_WithBodyPreview_ReturnsFilledText()
    {
        var seed = await SeedManualAsync(bodyPreview: "Olá {{1}}, parcela {{2}}.");

        var response = await ClientAs("Finance").PostAsJsonAsync("/messages/preview", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = (await response.Content.ReadFromJsonAsync<PreviewResponse>())!;
        Assert.Equal(seed.Installments[0], preview.InstallmentId);
        Assert.Equal("cliente.nome", preview.Parameters[0].Field);
        Assert.Equal("Cliente Manual", preview.Parameters[0].Value);
        Assert.Equal("1/3", preview.Parameters[1].Value);
        Assert.Equal("Olá Cliente Manual, parcela 1/3.", preview.Text);
        Assert.Null(preview.IneligibleReason);
    }

    public sealed record BulkItem(Guid ChargeId, string Result, string? Reason, Guid? MessageId);

    [Fact]
    public async Task BulkMessage_MixedCharges_ReportsPerCharge()
    {
        var a = await SeedManualAsync(overdue: true);
        var b = await SeedManualAsync(overdue: true);
        var c = await SeedManualAsync(overdue: true);
        var noOptIn = await SeedManualAsync(optIn: false, overdue: true);
        var before = DateTimeOffset.UtcNow;

        var response = await ClientAs("Finance").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = a.TemplateId, chargeIds = new[] { a.ChargeId, noOptIn.ChargeId, b.ChargeId, c.ChargeId, a.ChargeId } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<List<BulkItem>>())!;
        Assert.Equal(4, items.Count);
        var skipped = Assert.Single(items, x => x.Result == "skipped");
        Assert.Equal(noOptIn.ChargeId, skipped.ChargeId);
        Assert.Equal("no-opt-in", skipped.Reason);
        var scheduled = items.Where(x => x.Result == "scheduled").ToList();
        Assert.Equal(3, scheduled.Count);
        using var scope = ScopeFor(EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var ids = scheduled.Select(x => x.MessageId!.Value).ToList();
        var messages = await db.Messages.Where(x => ids.Contains(x.Id)).OrderBy(x => x.ScheduledAt).ToListAsync();
        Assert.Equal(3, messages.Count);
        Assert.All(messages, m => Assert.Equal(EasyCob.Core.Modules.Messaging.MessageOrigin.Bulk, m.Origin));
        Assert.True(messages[0].ScheduledAt >= before.AddSeconds(-1));
        Assert.True(messages[1].ScheduledAt - messages[0].ScheduledAt >= TimeSpan.FromSeconds(2));
        Assert.True(messages[2].ScheduledAt - messages[1].ScheduledAt >= TimeSpan.FromSeconds(2));
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.Action == "message.bulk-sent" && x.EntityId == a.TemplateId.ToString()));
    }

    [Fact]
    public async Task BulkMessage_NonOverdueCharge_IsInvalid()
    {
        var open = await SeedManualAsync();

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = open.TemplateId, chargeIds = new[] { open.ChargeId, Guid.NewGuid() } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<List<BulkItem>>())!;
        Assert.Equal(2, items.Count);
        Assert.All(items, x => Assert.Equal("invalid", x.Result));
    }

    [Fact]
    public async Task BulkMessage_ChargeFromOtherTenant_IsInvalid()
    {
        var own = await SeedManualAsync(overdue: true);
        // Tenant próprio: SecondTenant precisa continuar sem clientes (Customers_DifferentTenant_DoesNotLeak).
        var otherTenant = Guid.NewGuid();
        using (var tenantScope = ScopeFor(otherTenant))
        {
            var tenantDb = tenantScope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            tenantDb.Tenants.Add(new Tenant { Id = otherTenant, Name = "Outro tenant" });
            await tenantDb.SaveChangesAsync();
        }
        var foreign = await SeedManualAsync(overdue: true, tenantId: otherTenant);

        var response = await ClientAs("Admin").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = own.TemplateId, chargeIds = new[] { foreign.ChargeId } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single((await response.Content.ReadFromJsonAsync<List<BulkItem>>())!);
        Assert.Equal("invalid", item.Result);
        Assert.Null(item.MessageId);
        using var scope = ScopeFor(otherTenant);
        Assert.False(await scope.ServiceProvider.GetRequiredService<EasyCobDbContext>().Messages.AnyAsync(x => x.ChargeId == foreign.ChargeId));
    }

    [Fact]
    public async Task BulkMessage_MoreThan200_IsBadRequest()
    {
        var seed = await SeedManualAsync(overdue: true);

        var response = await ClientAs("Owner").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = seed.TemplateId, chargeIds = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() });
        var empty = await ClientAs("Owner").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = seed.TemplateId, chargeIds = Array.Empty<Guid>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task BulkMessage_Collector_IsForbidden()
    {
        var seed = await SeedManualAsync(overdue: true);

        var response = await ClientAs("Collector").PostAsJsonAsync("/messages/bulk",
            new { messageTemplateId = seed.TemplateId, chargeIds = new[] { seed.ChargeId } });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task BulkMessage_Repeated_SkipsAsDuplicate()
    {
        var seed = await SeedManualAsync(overdue: true);
        var body = new { messageTemplateId = seed.TemplateId, chargeIds = new[] { seed.ChargeId } };

        await ClientAs("Admin").PostAsJsonAsync("/messages/bulk", body);
        var second = await (await ClientAs("Admin").PostAsJsonAsync("/messages/bulk", body)).Content.ReadFromJsonAsync<List<BulkItem>>();

        var item = Assert.Single(second!);
        Assert.Equal("skipped", item.Result);
        Assert.Equal("duplicate", item.Reason);
    }

    [Fact]
    public async Task Messages_List_IncludesInstallmentNumber()
    {
        var seed = await SeedManualAsync();
        var created = await ClientAs("Admin").PostAsJsonAsync("/messages/manual",
            new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId, installmentId = seed.Installments[1] });
        var id = (await created.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var list = await ClientAs("Viewer").GetFromJsonAsync<System.Text.Json.JsonElement>("/messages");

        var item = list.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal(2, item.GetProperty("installmentNumber").GetInt32());
        Assert.Equal(3, item.GetProperty("installmentCount").GetInt32());
    }

    [Fact]
    public async Task Messages_List_IncludesOriginAndTemplate()
    {
        var seed = await SeedManualAsync();
        var created = await ClientAs("Admin").PostAsJsonAsync("/messages/manual", new { chargeId = seed.ChargeId, messageTemplateId = seed.TemplateId });
        var id = (await created.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        string templateName;
        int templateVersion;
        using (var scope = ScopeFor(EasyCobApiFactory.FirstTenant))
        {
            var template = await scope.ServiceProvider.GetRequiredService<EasyCobDbContext>().MessageTemplates.SingleAsync(x => x.Id == seed.TemplateId);
            (templateName, templateVersion) = (template.Name, template.Version);
        }

        var list = await ClientAs("Viewer").GetFromJsonAsync<System.Text.Json.JsonElement>("/messages");

        var item = list.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal((int)EasyCob.Core.Modules.Messaging.MessageOrigin.Manual, item.GetProperty("origin").GetInt32());
        Assert.Equal(seed.Installments[0], item.GetProperty("installmentId").GetGuid());
        Assert.Equal(templateName, item.GetProperty("templateName").GetString());
        Assert.Equal(templateVersion, item.GetProperty("templateVersion").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, item.GetProperty("cancelReason").ValueKind);
        Assert.Equal(seed.ChargeId, item.GetProperty("chargeId").GetGuid());
        Assert.Equal("Manual", item.GetProperty("chargeDescription").GetString());
    }

    private HttpClient ClientAs(string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", role);
        return client;
    }

    private IServiceScope ScopeFor(Guid tenantId)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
        return scope;
    }

    private async Task<(Guid ChargeId, Guid TemplateId, Guid[] Installments)> SeedManualAsync(
        bool optIn = true, string? bodyPreview = null, bool optedOut = false, bool legacy = false, bool firstPaid = false, bool overdue = false,
        Guid? tenantId = null)
    {
        using var scope = ScopeFor(tenantId ?? EasyCobApiFactory.FirstTenant);
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var customer = new EasyCob.Core.Modules.Customers.Customer { Name = "Cliente Manual", PortfolioId = await CustomerTestData.PortfolioAsync(db, tenantId ?? EasyCobApiFactory.FirstTenant) };
        db.Customers.Add(customer);
        db.Contacts.Add(new EasyCob.Core.Modules.Customers.Contact { CustomerId = customer.Id, Phone = "5511988880000", WhatsAppOptIn = optIn, OptOutAt = optedOut ? DateTimeOffset.UtcNow : null });
        var charge = new EasyCob.Core.Modules.Billing.Charge { CustomerId = customer.Id, Description = "Manual", Amount = 300m, DueDate = new DateOnly(2027, 1, 10) };
        if (overdue) charge.Status = EasyCob.Core.Modules.Billing.ChargeStatus.Overdue;
        db.Charges.Add(charge);
        var installments = legacy ? [] : EasyCob.Core.Modules.Billing.InstallmentSchedule.Create(charge.Id, charge.Amount, 3, charge.DueDate);
        db.Installments.AddRange(installments);
        if (firstPaid) db.Payments.Add(new EasyCob.Core.Modules.Billing.Payment { ChargeId = charge.Id, Amount = 100m, PaidAt = DateTimeOffset.UtcNow });
        var template = new EasyCob.Core.Modules.Messaging.MessageTemplate
        {
            Name = "manual",
            MetaTemplateId = "manual",
            Language = "pt_BR",
            Parameters = ["cliente.nome", "parcela.numero"],
            BodyPreview = bodyPreview
        };
        db.MessageTemplates.Add(template);
        await db.SaveChangesAsync();
        return (charge.Id, template.Id, installments.OrderBy(x => x.Number).Select(x => x.Id).ToArray());
    }

    [Fact]
    public async Task MessageResolve_AmbiguousDelivery_RequiresExternalIdAndPersistsSentState()
    {
        Guid messageId;
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = EasyCobApiFactory.FirstTenant;
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            var message = new EasyCob.Core.Modules.Messaging.Message
            {
                ConversationId = Guid.NewGuid(),
                MessageTemplateId = Guid.NewGuid(),
                Recipient = "11999998888",
                ScheduledAt = DateTimeOffset.UtcNow,
                Status = EasyCob.Core.Modules.Messaging.MessageStatus.Sending
            };
            db.Messages.Add(message);
            await db.SaveChangesAsync();
            messageId = message.Id;
        }
        var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        admin.DefaultRequestHeaders.Add("X-Role", "Admin");

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/messages/{messageId}/resolve", new { sent = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/messages/{messageId}/resolve", new { sent = true, externalId = "wamid.reconciled" })).StatusCode);
        using var verificationScope = factory.Services.CreateScope();
        verificationScope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = EasyCobApiFactory.FirstTenant;
        var saved = await verificationScope.ServiceProvider.GetRequiredService<EasyCobDbContext>().Messages.SingleAsync(x => x.Id == messageId);
        Assert.Equal(EasyCob.Core.Modules.Messaging.MessageStatus.Sent, saved.Status);
        Assert.Equal("wamid.reconciled", saved.ExternalId);
        Assert.NotNull(saved.SentAt);
    }

    [Fact]
    public async Task WhatsAppWebhook_InvalidSignature_IsUnauthorized()
    {
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        content.Headers.Add("X-Hub-Signature-256", "sha256=invalid");

        var response = await factory.CreateClient().PostAsync("/webhooks/whatsapp", content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WhatsAppWebhook_RepeatedSignedEvent_IsProcessedOnce()
    {
        var client = factory.CreateClient();
        const string body = "{\"entry\":[{\"changes\":[{\"value\":{\"metadata\":{\"phone_number_id\":\"phone-1\"},\"statuses\":[{\"id\":\"wamid-1\",\"status\":\"delivered\"}]}}]}]}";
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("CHANGE_ME"), Encoding.UTF8.GetBytes(body)));
        using var first = new StringContent(body, Encoding.UTF8, "application/json");
        first.Headers.Add("X-Hub-Signature-256", $"sha256={signature}");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/webhooks/whatsapp", first)).StatusCode);
        using var second = new StringContent(body, Encoding.UTF8, "application/json");
        second.Headers.Add("X-Hub-Signature-256", $"sha256={signature}");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/webhooks/whatsapp", second)).StatusCode);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = EasyCobApiFactory.FirstTenant;
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        Assert.Equal(1, await db.InboxMessages.CountAsync(x => x.ExternalId == "whatsapp:wamid-1:delivered"));
    }

    [Fact]
    public async Task WhatsAppWebhook_OptOut_NormalizesSenderAndRecordsReason()
    {
        var suffix = Random.Shared.Next(1000000, 9999999).ToString();
        var localPhone = "119" + suffix;
        var sender = "55" + localPhone;
        Guid contactId;
        using (var scope = ScopeFor(EasyCobApiFactory.FirstTenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            var customer = new Customer { Name = "Opt-out" };
            db.Customers.Add(customer);
            var contact = new Contact { CustomerId = customer.Id, Phone = localPhone, WhatsAppOptIn = true };
            db.Contacts.Add(contact);
            await db.SaveChangesAsync();
            contactId = contact.Id;
        }
        var body = JsonSerializer.Serialize(new { entry = new[] { new { changes = new[] { new { value = new { metadata = new { phone_number_id = "phone-1" }, messages = new[] { new { id = Guid.NewGuid().ToString("N"), from = sender, text = new { body = "sair" } } } } } } } } });
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("CHANGE_ME"), Encoding.UTF8.GetBytes(body)));
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        content.Headers.Add("X-Hub-Signature-256", $"sha256={signature}");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().PostAsync("/webhooks/whatsapp", content)).StatusCode);
        using var verify = ScopeFor(EasyCobApiFactory.FirstTenant);
        var saved = await verify.ServiceProvider.GetRequiredService<EasyCobDbContext>().Contacts.SingleAsync(x => x.Id == contactId);
        Assert.False(saved.WhatsAppOptIn);
        Assert.Equal("whatsapp", saved.OptOutReason);
        Assert.NotNull(saved.OptOutAt);
    }

    [Fact]
    public async Task TenantSettings_OwnerUpdate_PersistsAndViewerIsForbidden()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.SecondTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", "Owner");
        var payload = new { name = "Empresa Atualizada", timeZone = "UTC", currency = "USD", whatsAppPhoneNumberId = "phone-2" };

        var response = await client.PutAsJsonAsync("/tenant/settings", payload);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var tenant = await client.GetFromJsonAsync<TenantResponse>("/tenant");
        Assert.Equal("Empresa Atualizada", tenant!.Name);
        Assert.Equal("UTC", tenant.TimeZone);
        Assert.Equal("USD", tenant.Currency);
        Assert.Equal("phone-2", tenant.WhatsAppPhoneNumberId);

        var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.FirstTenant.ToString());
        viewer.DefaultRequestHeaders.Add("X-Role", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync("/tenant/settings", payload)).StatusCode);
    }

    [Fact]
    public async Task TenantMe_GroupPromotedToOwner_ReturnsOwnerRoleAsText()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", EasyCobApiFactory.SecondTenant.ToString());
        client.DefaultRequestHeaders.Add("X-Subject", "responsavel");
        client.DefaultRequestHeaders.Add("X-Role", "Viewer");
        Assert.Equal("Viewer", (await client.GetFromJsonAsync<MeResponse>("/tenant/me"))!.Role);

        client.DefaultRequestHeaders.Remove("X-Role");
        client.DefaultRequestHeaders.Add("X-Role", "Owner");

        Assert.Equal("Owner", (await client.GetFromJsonAsync<MeResponse>("/tenant/me"))!.Role);
        var users = await client.GetFromJsonAsync<List<MeResponse>>("/tenant/users");
        Assert.Contains(users!, x => x.Role == "Owner");
    }

    [Fact]
    public async Task OpenApi_AnonymousRequest_ReturnsContract()
    {
        var response = await factory.CreateClient().GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Api_ResponseIncludesSecurityHeaders()
    {
        var response = await factory.CreateClient().GetAsync("/health/live");

        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task WhatsAppWebhook_ExcessRequests_ReturnsTooManyRequests()
    {
        var client = factory.CreateClient();
        HttpResponseMessage? response = null;
        for (var attempt = 0; attempt < 125 && response?.StatusCode != HttpStatusCode.TooManyRequests; attempt++)
            response = await client.GetAsync("/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=invalid&hub.challenge=x");

        Assert.Equal(HttpStatusCode.TooManyRequests, response!.StatusCode);
        Assert.True(response.Headers.Contains("Retry-After"));
    }

    private sealed record IdResponse(Guid Id);
    private sealed record CustomerResponse(Guid Id, string Name);
    private sealed record CustomerDetailResponse(ContactResponse[] Contacts);
    private sealed record ContactResponse(string? Phone, bool WhatsAppOptIn, DateTimeOffset? ConsentAt, DateTimeOffset? OptOutAt);
    private sealed record AuditResponse(DateTimeOffset OccurredAt);
    private sealed record RuleResponse(Guid Id, bool Active);
    private sealed record ChargeResponse(InstallmentResponse[] Installments);
    private sealed record ChargeStatusResponse(int Status, PaymentResponse[] Payments);
    private sealed record PaymentResponse(decimal Amount, DateTimeOffset PaidAt);
    private sealed record InstallmentResponse(decimal Amount);
    private sealed record ReasonResponse(string Reason);
    private sealed record PreviewParameter(string Field, string Value);
    private sealed record PreviewResponse(Guid InstallmentId, PreviewParameter[] Parameters, string? Text, string? IneligibleReason);
    private sealed record MeResponse(Guid Id, string Email, string Role);
    private sealed record TenantResponse(Guid Id, string Name, string TimeZone, string Currency, string? WhatsAppPhoneNumberId);
}

public sealed class EasyCobApiFactory : WebApplicationFactory<Program>
{
    public static readonly Guid FirstTenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid SecondTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<EasyCobDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<EasyCobDbContext>>();
            services.RemoveAll<IDatabaseProvider>();
            services.RemoveAll<EasyCobDbContext>();
            services.AddDbContext<EasyCobDbContext>(options => options.UseInMemoryDatabase("api-tests"));
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        if (!db.Tenants.Any())
        {
            db.Tenants.AddRange(
                new Tenant { Id = FirstTenant, Name = "Tenant 1", WhatsAppPhoneNumberId = "phone-1" },
                new Tenant { Id = SecondTenant, Name = "Tenant 2" });
            db.SaveChanges();
        }
        return host;
    }
}

public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var tenant = Request.Headers["X-Tenant-Id"].ToString();
        var role = Request.Headers["X-Role"].ToString();
        if (string.IsNullOrWhiteSpace(tenant)) return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([
            new Claim("sub", Request.Headers.TryGetValue("X-Subject", out var subject) ? subject.ToString() : $"test-{tenant}-{role}"),
            new Claim("email", "test@example.com"),
            new Claim("tenant_id", tenant),
            new Claim("cognito:groups", role)
        ], Scheme.Name, "name", "cognito:groups");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
