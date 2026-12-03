using System.Net;
using System.Text.Json;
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

public sealed class WhatsAppDispatcherTests
{
    // 07/01/2027 09:00 em São Paulo (UTC-3): lembrete de -3 dias da parcela 1, que vence em 10/01/2027.
    private static readonly DateTimeOffset Now = new(2027, 1, 7, 12, 0, 0, TimeSpan.Zero);
    private const string Phone = "5511999990000";

    [Fact]
    public async Task Prepare_InstallmentPaid_CancelsWithInstallmentPaid()
    {
        var fixture = await Fixture.CreateAsync(installmentNumber: 2, payments: [400m], status: ChargeStatus.PartiallyPaid);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("installment-paid");
    }

    [Fact]
    public async Task Prepare_ChargeCancelled_CancelsWithChargeCancelled()
    {
        var fixture = await Fixture.CreateAsync(status: ChargeStatus.Cancelled);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("charge-cancelled");
    }

    [Fact]
    public async Task Prepare_ChargePaid_CancelsWithChargePaid()
    {
        var fixture = await Fixture.CreateAsync(payments: [600m], status: ChargeStatus.Paid);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("charge-paid");
    }

    [Fact]
    public async Task Prepare_ContactOptedOutAfterScheduling_CancelsWithOptOut()
    {
        var fixture = await Fixture.CreateAsync();
        await fixture.UpdateContactAsync(contact =>
        {
            contact.WhatsAppOptIn = false;
            contact.OptOutAt = Now.AddDays(-1);
        });

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("opt-out");
    }

    [Fact]
    public async Task Prepare_ContactWithoutOptIn_CancelsWithNoOptIn()
    {
        var fixture = await Fixture.CreateAsync();
        await fixture.UpdateContactAsync(contact => contact.WhatsAppOptIn = false);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("no-opt-in");
    }

    [Fact]
    public async Task Prepare_RecipientWithoutContact_CancelsWithNoOptIn()
    {
        var fixture = await Fixture.CreateAsync(recipient: "5511888880000");

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("no-opt-in");
    }

    [Fact]
    public async Task Prepare_ArchivedCustomer_CancelsWithCustomerArchived()
    {
        var fixture = await Fixture.CreateAsync(archived: true);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("customer-archived");
    }

    [Fact]
    public async Task Prepare_EligibleMessage_RendersAndStoresParameters()
    {
        var fixture = await Fixture.CreateAsync();

        var result = await fixture.PrepareAsync();

        Assert.Equal(["Maria", "R$ 200,00", "10/01/2027"], result);
        var message = await fixture.LoadMessageAsync();
        Assert.Equal(MessageStatus.Sending, message.Status);
        Assert.Null(message.CancelReason);
        Assert.Equal(["Maria", "R$ 200,00", "10/01/2027"], message.RenderedParameters);
    }

    [Fact]
    public async Task Prepare_AllFields_RendersBalanceNumberAndDaysOverdueInTenantDate()
    {
        // 04/02/2027 01:00 UTC ainda é 03/02/2027 em São Paulo: parcela 2 (venc. 10/02) sem atraso,
        // parcela 1 (venc. 10/01) com 24 dias de atraso.
        var fixture = await Fixture.CreateAsync(
            parameters: [.. TemplateFields.All], installmentNumber: 1, payments: [50m], status: ChargeStatus.Overdue);

        var result = await fixture.PrepareAsync(new DateTimeOffset(2027, 2, 4, 1, 0, 0, TimeSpan.Zero));

        Assert.Equal(
            ["Maria", "Padaria Central", "Mensalidade", "R$ 550,00", "1/3", "R$ 200,00", "10/01/2027", "24"],
            result);
    }

    [Fact]
    public async Task Prepare_LegacyMessageWithoutInstallmentOrFields_ReturnsEmptyParameters()
    {
        var fixture = await Fixture.CreateAsync(parameters: [], installmentNumber: null);

        var result = await fixture.PrepareAsync();

        Assert.NotNull(result);
        Assert.Empty(result);
        var message = await fixture.LoadMessageAsync();
        Assert.Equal(MessageStatus.Sending, message.Status);
        Assert.Empty(message.RenderedParameters!);
    }

    [Fact]
    public async Task Prepare_MessageWithoutChargeAndTemplateWithFields_FailsWithContextUnavailable()
    {
        var fixture = await Fixture.CreateAsync(withCharge: false);

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        var message = await fixture.LoadMessageAsync();
        Assert.Equal(MessageStatus.Failed, message.Status);
        Assert.Equal("context-unavailable", message.FailureCode);
    }

    [Fact]
    public async Task Prepare_MessageWithoutChargeAndTemplateWithoutFields_ReturnsEmptyParameters()
    {
        var fixture = await Fixture.CreateAsync(parameters: [], withCharge: false);

        var result = await fixture.PrepareAsync();

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task Prepare_SameTemplateSentWithin24h_CancelsWithDuplicate()
    {
        var fixture = await Fixture.CreateAsync(previousSentAt: Now.AddHours(-1));

        var result = await fixture.PrepareAsync();

        Assert.Null(result);
        await fixture.AssertCancelledAsync("duplicate");
    }

    [Fact]
    public async Task Prepare_SameTemplateSentMoreThan24hAgo_Sends()
    {
        var fixture = await Fixture.CreateAsync(previousSentAt: Now.AddHours(-25));

        var result = await fixture.PrepareAsync();

        Assert.Equal(["Maria", "R$ 200,00", "10/01/2027"], result);
        Assert.Equal(MessageStatus.Sending, (await fixture.LoadMessageAsync()).Status);
    }

    [Fact]
    public async Task Send_PrepareThrows_ReturnsToPendingWithPrepareError()
    {
        var fixture = await Fixture.CreateAsync(timeZone: "Invalid/Zone");
        var handler = new RecordingHandler();
        using var dispatcher = fixture.Dispatcher(handler);
        var before = DateTimeOffset.UtcNow;

        await dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None);

        Assert.Equal(0, handler.Calls);
        var message = await fixture.LoadMessageAsync();
        Assert.Equal(MessageStatus.Pending, message.Status);
        Assert.Equal("prepare-error", message.FailureCode);
        Assert.True(message.ScheduledAt > before);
        Assert.Equal(1, message.Attempts);
        Assert.Null(message.RenderedParameters);
    }

    [Fact]
    public async Task Send_CancelledMessage_DoesNotCallMeta()
    {
        var fixture = await Fixture.CreateAsync(status: ChargeStatus.Cancelled);
        var handler = new RecordingHandler();

        using var dispatcher = fixture.Dispatcher(handler);
        await dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None);

        Assert.Equal(0, handler.Calls);
        await fixture.AssertCancelledAsync("charge-cancelled");
    }

    [Fact]
    public async Task Prepare_ChargeFromOtherTenant_FailsContextUnavailable()
    {
        var fixture = await Fixture.CreateAsync(chargeInOtherTenant: true);
        var handler = new RecordingHandler();

        using var dispatcher = fixture.Dispatcher(handler);
        await dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None);

        Assert.Equal(0, handler.Calls);
        var message = await fixture.LoadMessageAsync();
        Assert.Equal(MessageStatus.Failed, message.Status);
        Assert.Equal("context-unavailable", message.FailureCode);
        Assert.Null(message.RenderedParameters);
    }

    [Fact]
    public void Payload_WithParameters_SerializesBodyComponent()
    {
        var template = new MessageTemplate { Name = "cobranca_vencendo", MetaTemplateId = "cobranca_vencendo", Language = "pt_BR" };

        var payload = WhatsAppPayload.Build(Phone, template, ["Maria", "R$ 200,00", "10/01/2027"]);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
        var root = json.RootElement;
        Assert.Equal("whatsapp", root.GetProperty("messaging_product").GetString());
        Assert.Equal(Phone, root.GetProperty("to").GetString());
        Assert.Equal("template", root.GetProperty("type").GetString());
        var templateJson = root.GetProperty("template");
        Assert.Equal("cobranca_vencendo", templateJson.GetProperty("name").GetString());
        Assert.Equal("pt_BR", templateJson.GetProperty("language").GetProperty("code").GetString());
        var component = Assert.Single(templateJson.GetProperty("components").EnumerateArray());
        Assert.Equal("body", component.GetProperty("type").GetString());
        var parameters = component.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.All(parameters, p => Assert.Equal("text", p.GetProperty("type").GetString()));
        Assert.Equal(["Maria", "R$ 200,00", "10/01/2027"], parameters.Select(p => p.GetProperty("text").GetString()));
    }

    [Fact]
    public void Payload_WithoutParameters_OmitsComponents()
    {
        var template = new MessageTemplate { Name = "aviso", MetaTemplateId = "aviso", Language = "pt_BR" };

        var payload = WhatsAppPayload.Build(Phone, template, []);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
        var templateJson = json.RootElement.GetProperty("template");
        Assert.Equal("aviso", templateJson.GetProperty("name").GetString());
        Assert.False(templateJson.TryGetProperty("components", out _));
    }

    [Fact]
    public async Task Send_OutsideBusinessHours_DefersWithoutCallingMeta()
    {
        var fixture = await Fixture.CreateAsync();
        var handler = new RecordingHandler();
        using var dispatcher = fixture.Dispatcher(handler);
        var saturdayClose = new DateTimeOffset(2027, 1, 9, 17, 0, 0, TimeSpan.Zero);

        await dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None, saturdayClose);

        var message = await fixture.LoadMessageAsync();
        Assert.Equal(0, handler.Calls);
        Assert.Equal(MessageStatus.Pending, message.Status);
        Assert.Equal(new DateTimeOffset(2027, 1, 11, 11, 0, 0, TimeSpan.Zero), message.ScheduledAt);
        Assert.Equal(0, message.Attempts);
    }

    [Theory]
    [InlineData("2027-01-08T10:59:00Z", "2027-01-08T11:00:00Z")]
    [InlineData("2027-01-08T11:00:00Z", "2027-01-08T11:00:00Z")]
    [InlineData("2027-01-08T22:59:00Z", "2027-01-08T22:59:00Z")]
    [InlineData("2027-01-08T23:00:00Z", "2027-01-09T11:00:00Z")]
    [InlineData("2027-01-09T17:00:00Z", "2027-01-11T11:00:00Z")]
    [InlineData("2027-04-21T12:00:00Z", "2027-04-22T11:00:00Z")]
    public void NextOpening_BoundariesAndHoliday_ReturnsExpectedInstant(string input, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        Assert.Equal(DateTimeOffset.Parse(expected), BusinessHours.NextOpening(DateTimeOffset.Parse(input), zone));
    }

    [Fact]
    public async Task Send_TerminalFailure_DeliversSanitizedAlertToLocalReceiver()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var fixture = await Fixture.CreateAsync(attempts: 5);
        using var dispatcher = fixture.Dispatcher(new RetryAfterHandler(), $"http://localhost:{port}/");
        var send = dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None, Now);
        var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(15));
        using var reader = new StreamReader(context.Request.InputStream);
        var body = await reader.ReadToEndAsync();
        context.Response.StatusCode = 204;
        context.Response.Close();
        await send;

        Assert.Contains("meta-429", body);
        Assert.DoesNotContain(Phone, body);
        Assert.Equal(MessageStatus.Failed, (await fixture.LoadMessageAsync()).Status);
    }

    [Fact]
    public async Task Send_Meta429_RespectsRetryAfterWithoutImmediateResend()
    {
        var fixture = await Fixture.CreateAsync();
        var handler = new RetryAfterHandler();
        using var dispatcher = fixture.Dispatcher(handler);
        await dispatcher.Send(await fixture.LoadMessageAsync(), CancellationToken.None, Now);

        var message = await fixture.LoadMessageAsync();
        Assert.Equal(1, handler.Calls);
        Assert.Equal(MessageStatus.Pending, message.Status);
        Assert.Equal("meta-429", message.FailureCode);
        Assert.True(message.ScheduledAt >= Now.AddMinutes(10));
    }

    private sealed class RetryAfterHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => name == "alerts" ? new HttpClient() : new(handler, disposeHandler: false) { BaseAddress = new Uri("https://graph.facebook.com/") };
    }

    private sealed class Fixture(ServiceProvider provider, Guid tenantId, Guid messageId, Guid contactId)
    {
        public WhatsAppDispatcher Dispatcher(HttpMessageHandler handler, string? alertUrl = null) => new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StubHttpClientFactory(handler),
            NullLogger<WhatsAppDispatcher>.Instance,
            "v23.0", alertUrl);

        public static async Task<Fixture> CreateAsync(
            List<string>? parameters = null,
            int? installmentNumber = 1,
            decimal[]? payments = null,
            ChargeStatus status = ChargeStatus.Open,
            bool archived = false,
            bool withCharge = true,
            string recipient = Phone,
            string timeZone = "America/Sao_Paulo",
            DateTimeOffset? previousSentAt = null,
            bool chargeInOtherTenant = false,
            int attempts = 1)
        {
            var services = new ServiceCollection();
            var database = Guid.NewGuid().ToString();
            services.AddScoped<TenantContext>();
            services.AddDbContext<EasyCobDbContext>(options => options.UseInMemoryDatabase(database));
            var provider = services.BuildServiceProvider();

            using var scope = provider.CreateScope();
            var tenant = new Tenant { Name = "Padaria Central", TimeZone = timeZone, Currency = "BRL", WhatsAppPhoneNumberId = "123" };
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            db.Tenants.Add(tenant);
            var customer = new Customer { Name = "Maria", ArchivedAt = archived ? Now.AddDays(-2) : null };
            db.Customers.Add(customer);
            var contact = new Contact { CustomerId = customer.Id, Phone = Phone, WhatsAppOptIn = true, ConsentAt = Now.AddDays(-30) };
            db.Contacts.Add(contact);
            var charge = new Charge
            {
                CustomerId = customer.Id,
                Description = "Mensalidade",
                Amount = 600m,
                DueDate = new DateOnly(2027, 1, 10),
                Status = status
            };
            db.Charges.Add(charge);
            var installments = InstallmentSchedule.Create(charge.Id, charge.Amount, 3, charge.DueDate);
            db.Installments.AddRange(installments);
            foreach (var amount in payments ?? [])
                db.Payments.Add(new Payment { ChargeId = charge.Id, Amount = amount, PaidAt = Now.AddDays(-1) });
            var template = new MessageTemplate
            {
                Name = "cobranca_vencendo",
                MetaTemplateId = "cobranca_vencendo",
                Language = "pt_BR",
                Parameters = parameters ?? ["cliente.nome", "parcela.valor", "parcela.vencimento"]
            };
            db.MessageTemplates.Add(template);
            var conversation = new Conversation { CustomerId = customer.Id, LastMessageAt = Now.AddDays(-3) };
            db.Conversations.Add(conversation);
            var message = new Message
            {
                ConversationId = conversation.Id,
                ChargeId = withCharge ? charge.Id : null,
                InstallmentId = withCharge && installmentNumber is { } number ? installments[number - 1].Id : null,
                MessageTemplateId = template.Id,
                Recipient = recipient,
                ScheduledAt = Now,
                Status = MessageStatus.Sending,
                Attempts = attempts
            };
            if (chargeInOtherTenant)
            {
                // Cobrança de outro tenant: a mensagem aponta para um Id que não existe no tenant dela.
                using var otherScope = provider.CreateScope();
                var other = new Tenant { Name = "Outro tenant", TimeZone = timeZone };
                otherScope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = other.Id;
                var otherDb = otherScope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
                otherDb.Tenants.Add(other);
                var otherCustomer = new Customer { Name = "Outro cliente" };
                otherDb.Customers.Add(otherCustomer);
                otherDb.Contacts.Add(new Contact { CustomerId = otherCustomer.Id, Phone = Phone, WhatsAppOptIn = true });
                var otherCharge = new Charge { CustomerId = otherCustomer.Id, Description = "Outra", Amount = 600m, DueDate = charge.DueDate };
                otherDb.Charges.Add(otherCharge);
                await otherDb.SaveChangesAsync();
                message.ChargeId = otherCharge.Id;
                message.InstallmentId = null;
            }
            db.Messages.Add(message);
            if (previousSentAt is { } sentAt)
            {
                // Mesma parcela e template já enviada (ex.: envio manual antes do horário da régua).
                db.Messages.Add(new Message
                {
                    ConversationId = conversation.Id,
                    ChargeId = message.ChargeId,
                    InstallmentId = message.InstallmentId,
                    MessageTemplateId = template.Id,
                    Recipient = recipient,
                    Origin = MessageOrigin.Manual,
                    ScheduledAt = sentAt,
                    SentAt = sentAt,
                    Status = MessageStatus.Sent
                });
            }
            await db.SaveChangesAsync();
            return new Fixture(provider, tenant.Id, message.Id, contact.Id);
        }

        public async Task<IReadOnlyList<string>?> PrepareAsync(DateTimeOffset? now = null)
        {
            // Como no dispatcher: escopo sem tenant resolvido, consultas com IgnoreQueryFilters.
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            var message = await db.Messages.IgnoreQueryFilters().SingleAsync(x => x.Id == messageId);
            var result = await WhatsAppDispatcher.PrepareAsync(db, message, now ?? Now, CancellationToken.None);
            await db.SaveChangesAsync();
            return result;
        }

        public async Task UpdateContactAsync(Action<Contact> update)
        {
            using var scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenantId;
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            update(await db.Contacts.SingleAsync(x => x.Id == contactId));
            await db.SaveChangesAsync();
        }

        public async Task<Message> LoadMessageAsync()
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            return await db.Messages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == messageId);
        }

        public async Task AssertCancelledAsync(string reason)
        {
            var message = await LoadMessageAsync();
            Assert.Equal(MessageStatus.Cancelled, message.Status);
            Assert.Equal(reason, message.CancelReason);
            Assert.Null(message.RenderedParameters);
        }
    }
}
