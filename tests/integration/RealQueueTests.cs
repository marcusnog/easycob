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
using System.Diagnostics;

namespace EasyCob.IntegrationTests;

public sealed class RealQueueTests
{
    [RealInfrastructureFact]
    public async Task Process_KilledAfterWrite_RedeliveryCommitsOnce()
    {
        var connectionString = Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")!;
        var queueEndpoint = Environment.GetEnvironmentVariable("EASYCOB_TEST_SQS")!;
        var services = new ServiceCollection();
        services.AddScoped<TenantContext>();
        services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(connectionString));
        using var provider = services.BuildServiceProvider();
        using var sqs = new AmazonSQSClient(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig { ServiceURL = queueEndpoint, AuthenticationRegion = "us-east-1" });
        var queue = await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = $"kill-{Guid.NewGuid():N}", Attributes = new() { ["VisibilityTimeout"] = "2" } });
        var tenant = new Tenant { Name = "Teste de interrupção", TimeZone = "UTC", Currency = "BRL" };
        using (var setup = provider.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            await db.Database.MigrateAsync();
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
        }
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var trigger = new NpgsqlCommand("CREATE FUNCTION test_pause_inbox() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_advisory_xact_lock(8431725); RETURN NEW; END $$; CREATE TRIGGER test_pause AFTER INSERT ON inbox_messages FOR EACH ROW EXECUTE FUNCTION test_pause_inbox()", connection))
            await trigger.ExecuteNonQueryAsync();
        await using var gate = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(8431725)", connection, gate)) await hold.ExecuteNonQueryAsync();
        Process? process = null;
        var released = false;
        try
        {
            var eventId = Guid.NewGuid().ToString();
            await sqs.SendMessageAsync(new SendMessageRequest
            {
                QueueUrl = queue.QueueUrl,
                MessageBody = "{\"DueDate\":\"2030-01-10\",\"Amount\":42.00}",
                MessageAttributes = new()
                {
                    ["event_id"] = new() { DataType = "String", StringValue = eventId },
                    ["event_type"] = new() { DataType = "String", StringValue = "billing.charge-created.v1" },
                    ["tenant_id"] = new() { DataType = "String", StringValue = tenant.Id.ToString() }
                }
            });
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "EasyCob.slnx"))) root = root.Parent;
            Assert.NotNull(root);
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root.FullName };
            start.ArgumentList.Add("run"); start.ArgumentList.Add("--no-build"); start.ArgumentList.Add("--project"); start.ArgumentList.Add("apps/worker/EasyCob.Worker.csproj");
            start.Environment["ConnectionStrings__Postgres"] = connectionString;
            start.Environment["AWS__QueueUrl"] = queue.QueueUrl;
            start.Environment["AWS__Region"] = "us-east-1";
            start.Environment["AWS_ENDPOINT_URL_SQS"] = queueEndpoint;
            start.Environment["AWS_ACCESS_KEY_ID"] = "test";
            start.Environment["AWS_SECRET_ACCESS_KEY"] = "test";
            start.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            start.Environment["WhatsApp__Enabled"] = "false";
            process = Process.Start(start) ?? throw new InvalidOperationException("Worker de teste não iniciou.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (true)
            {
                await using var waiting = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND objid = 8431725)", connection, gate);
                if ((bool)(await waiting.ExecuteScalarAsync(deadline.Token))!) break;
                Assert.False(process.HasExited, "Worker saiu antes de inserir a inbox.");
                await Task.Delay(100, deadline.Token);
            }
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            await gate.RollbackAsync();
            released = true;
            using (var before = provider.CreateScope())
            {
                before.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
                var db = before.ServiceProvider.GetRequiredService<EasyCobDbContext>();
                Assert.Equal(0, await db.InboxMessages.CountAsync());
                Assert.Equal(0, await db.DailyBalances.CountAsync());
            }
            var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = queue.QueueUrl, WaitTimeSeconds = 10, MessageAttributeNames = ["All"] });
            using var consumer = new SqsConsumer(provider.GetRequiredService<IServiceScopeFactory>(), sqs, NullLogger<SqsConsumer>.Instance, queue.QueueUrl);
            await consumer.ProcessAsync(Assert.Single(received.Messages), CancellationToken.None);
            using var verify = provider.CreateScope();
            verify.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            var result = verify.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            Assert.Equal(1, await result.InboxMessages.CountAsync());
            Assert.Equal(42m, (await result.DailyBalances.SingleAsync()).Receivable);
        }
        finally
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            process?.Dispose();
            if (!released) await gate.RollbackAsync();
            await using var cleanup = new NpgsqlCommand("DROP TRIGGER IF EXISTS test_pause ON inbox_messages; DROP FUNCTION IF EXISTS test_pause_inbox()", connection);
            await cleanup.ExecuteNonQueryAsync();
            await sqs.DeleteQueueAsync(queue.QueueUrl);
        }
    }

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
    public async Task Alert_PermanentRejection_DoesNotBlockNextAlert()
    {
        var services = new ServiceCollection();
        services.AddScoped<TenantContext>();
        services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES")!));
        using var provider = services.BuildServiceProvider();
        var tenant = new Tenant { Name = "Rejeição isolada", TimeZone = "UTC", Currency = "BRL" };
        var first = new OutboxMessage { Type = "messaging.failure-alert.v1", Payload = "{\"code\":\"first\"}", OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-2) };
        var second = new OutboxMessage { Type = "messaging.failure-alert.v1", Payload = "{\"code\":\"second\"}", OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
            await db.Database.MigrateAsync();
            db.Tenants.Add(tenant);
            scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
            db.OutboxMessages.AddRange(first, second);
            await db.SaveChangesAsync();
        }
        var handler = new RejectFirstHandler();
        using var publisher = new FailureAlertPublisher(provider.GetRequiredService<IServiceScopeFactory>(), new AlertFactory(handler), NullLogger<FailureAlertPublisher>.Instance, "http://localhost/test", "segredo-teste");
        await publisher.PublishNextAsync(CancellationToken.None);
        await publisher.PublishNextAsync(CancellationToken.None);
        using var verify = provider.CreateScope();
        verify.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var rows = await verify.ServiceProvider.GetRequiredService<EasyCobDbContext>().OutboxMessages.ToListAsync();
        Assert.Equal("messaging.failure-alert.rejected.v1", rows.Single(x => x.Id == first.Id).Type);
        Assert.Null(rows.Single(x => x.Id == first.Id).PublishedAt);
        Assert.NotNull(rows.Single(x => x.Id == second.Id).PublishedAt);
        Assert.Equal([first.Id.ToString(), second.Id.ToString()], handler.Keys);
    }

    private sealed class RejectFirstHandler : HttpMessageHandler
    {
        public List<string> Keys { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            return Task.FromResult(new HttpResponseMessage(Keys.Count == 1 ? System.Net.HttpStatusCode.BadRequest : System.Net.HttpStatusCode.NoContent));
        }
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
