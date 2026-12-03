using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using EasyCob.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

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
            await Task.WhenAll(first.ProcessAsync(Assert.Single(firstDelivery.Messages), CancellationToken.None), second.ProcessAsync(Assert.Single(secondDelivery.Messages), CancellationToken.None));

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
}

internal sealed class RealInfrastructureFactAttribute : FactAttribute
{
    public RealInfrastructureFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("EASYCOB_TEST_POSTGRES") is null || Environment.GetEnvironmentVariable("EASYCOB_TEST_SQS") is null)
            Skip = "Requer PostgreSQL e ElasticMQ isolados; consulte tests/real-infra/README.md.";
    }
}
