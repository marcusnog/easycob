using System.Net.Http.Headers;
using System.Text;
using EasyCob.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Worker;

public sealed class FailureAlertPublisher(IServiceScopeFactory scopes, IHttpClientFactory clients,
    ILogger<FailureAlertPublisher> logger, string url, string secret) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishNextAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning("Falha ao entregar alerta ({ExceptionType}); nova tentativa pendente", exception.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    public async Task PublishNextAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var alert = await db.OutboxMessages.FromSqlRaw("SELECT * FROM outbox_messages WHERE published_at IS NULL AND type = 'messaging.failure-alert.v1' ORDER BY occurred_at FOR UPDATE SKIP LOCKED LIMIT 1")
            .IgnoreQueryFilters().SingleOrDefaultAsync(ct);
        if (alert is null) { await transaction.CommitAsync(ct); return; }
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        request.Headers.Add("Idempotency-Key", alert.Id.ToString());
        request.Content = new StringContent(alert.Payload, Encoding.UTF8, "application/json");
        using var response = await clients.CreateClient("alerts").SendAsync(request, ct);
        if ((int)response.StatusCode >= 400 && (int)response.StatusCode < 500 &&
            response.StatusCode is not System.Net.HttpStatusCode.RequestTimeout and not System.Net.HttpStatusCode.TooManyRequests)
        {
            alert.Type = "messaging.failure-alert.rejected.v1";
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            logger.LogError("Alerta {AlertId} rejeitado pelo receptor com código {StatusCode}; ação humana necessária", alert.Id, (int)response.StatusCode);
            return;
        }
        response.EnsureSuccessStatusCode();
        alert.PublishedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
