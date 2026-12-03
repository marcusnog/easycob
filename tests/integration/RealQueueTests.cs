using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Audit;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using EasyCob.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EasyCob.IntegrationTests;

public sealed class RealQueueTests
{
    [RealInfrastructureFact]
    public async Task Process_ConcurrentDuplicatesAndRestart_AppliesEventOnce()
    {
        var services = new ServiceCollection();
        services.AddScoped<TenantContext>();
        services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")!));
        using var provider = services.BuildServiceProvider();
        using var sqs = new AmazonSQSClient(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig
        {
            ServiceURL = Environment.GetEnvironmentVariable("EASYCOB_TEST_SQS")!,
            AuthenticationRegion = "us-east-1"
        });
        var queue = await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = $"test-{Guid.NewGuid():N}" });
        try
        {
            var tenant = new Tenant { Name = "Teste isolado", TimeZone = "UTC", Currency = "BRL" };
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
                await db.Database.MigrateAsync();
                db.Tenants.Add(tenant);
                await db.SaveChangesAsync();
            }
            var eventId = Guid.NewGuid().ToString();
            var request = new SendMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                MessageBody = "{\"DueDate\":\"2030-01-10\",\"Amount\":42.00}",
                MessageAttributes = new Dictionary<string, MessageAttributeValue>
                {
                    ["event_id"] = new() { DataType = "String", StringValue = eventId },
                    ["event_type"] = new() { DataType = "String", StringValue = "billing.charge-created.v1" },
                    ["tenant_id"] = new() { DataType = "String", StringValue = tenant.Id.ToString() }
                }
            };
            await sqs.SendMessageAsync(request);
            await sqs.SendMessageAsync(request);
            var firstDelivery = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                WaitTimeSeconds = 5,
                MessageAttributeNames = ["All"]
            });
            var secondDelivery = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                WaitTimeSeconds = 5,
                MessageAttributeNames = ["All"]
            });
            var scopes = provider.GetRequiredService<IServiceScopeFactory>();
            using var first = new SqsConsumer(scopes, sqs, NullLogger<SqsConsumer>.Instance, queue.QueueUrl);
            using var second = new SqsConsumer(scopes, sqs, NullLogger<SqsConsumer>.Instance, queue.QueueUrl);
            await using (var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")))
            {
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@tenant, 0))", connection, transaction);
                command.Parameters.AddWithValue("tenant", tenant.Id.ToString());
                await command.ExecuteNonQueryAsync();
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.ProcessAsync(Assert.Single(firstDelivery.Messages), cancellation.Token));
                using var before = provider.CreateScope();
                before.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
                Assert.Equal(0, await before.ServiceProvider.GetRequiredService<EasyCobDbContext>().InboxMessages.CountAsync());
                await transaction.RollbackAsync();
            }
            await sqs.ChangeMessageVisibilityAsync(queue.QueueUrl, Assert.Single(firstDelivery.Messages).ReceiptHandle, 0);
            var redelivery = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                WaitTimeSeconds = 5,
                MessageAttributeNames = ["All"]
            });
            await Task.WhenAll(first.ProcessAsync(Assert.Single(redelivery.Messages), CancellationToken.None), second.ProcessAsync(Assert.Single(secondDelivery.Messages), CancellationToken.None));

            await sqs.SendMessageAsync(request);
            var replay = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                WaitTimeSeconds = 5,
                MessageAttributeNames = ["All"]
            });
            using var restarted = new SqsConsumer(scopes, sqs, NullLogger<SqsConsumer>.Instance, queue.QueueUrl);
            await restarted.ProcessAsync(Assert.Single(replay.Messages), CancellationToken.None);
            using var verify = provider.CreateScope();
            verify.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            var result = verify.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            Assert.Equal(42m, (await result.DailyBalances.SingleAsync()).Receivable);
            Assert.Equal(1, await result.InboxMessages.CountAsync());
        }
        finally { await sqs.DeleteQueueAsync(queue.QueueUrl); }
    }

    [RealInfrastructureFact]
    public async Task Alert_ReceiverUnavailableAndLostResponse_RetriesWithSameKey()
    {
        var services = new ServiceCollection();
        services.AddScoped<TenantContext>();
        services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")!));
        using var provider = services.BuildServiceProvider();
        var tenant = new Tenant { Name = "Alerta isolado", TimeZone = "UTC", Currency = "BRL" };
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            await db.Database.MigrateAsync();
            db.Tenants.Add(tenant);
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            db.OutboxMessages.Add(new OutboxMessage { Type = "messaging.failure-alert.v1", Payload = "{\"code\":\"meta-429\"}" });
            await db.SaveChangesAsync();
        }
        var handler = new AlertHandler();
        using var publisher = new FailureAlertPublisher(provider.GetRequiredService<IServiceScopeFactory>(), new AlertFactory(handler),
            NullLogger<FailureAlertPublisher>.Instance, "http://localhost/test", "segredo-teste");
        await Assert.ThrowsAsync<HttpRequestException>(() => publisher.PublishNextAsync(CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => publisher.PublishNextAsync(CancellationToken.None));
        using (var pending = provider.CreateScope())
        {
            pending.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            Assert.Null((await pending.ServiceProvider.GetRequiredService<EasyCobDbContext>().OutboxMessages.SingleAsync()).PublishedAt);
        }
        await publisher.PublishNextAsync(CancellationToken.None);
        Assert.Equal(3, handler.Keys.Count);
        Assert.Single(handler.Keys.Distinct());
        Assert.All(handler.Authorization, value => Assert.Equal("Bearer segredo-teste", value));
        using var verify = provider.CreateScope();
        verify.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        Assert.NotNull((await verify.ServiceProvider.GetRequiredService<EasyCobDbContext>().OutboxMessages.SingleAsync()).PublishedAt);
    }

    private sealed class AlertFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class AlertHandler : HttpMessageHandler
    {
        public List<string> Keys { get; } = [];
        public List<string?> Authorization { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            Authorization.Add(request.Headers.Authorization?.ToString());
            if (Keys.Count == 1) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            if (Keys.Count == 2) throw new HttpRequestException("resposta simulada perdida");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }
}

internal sealed class RealInfrastructureFactAttribute : FactAttribute
{
    public RealInfrastructureFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES") is null || Environment.GetEnvironmentVariable("EASYCOB_TEST_SQS") is null)
            Skip = "Requer PostgreSQL e ElasticMQ isolados; consulte tests/real-infra/README.md.";
    }
}
