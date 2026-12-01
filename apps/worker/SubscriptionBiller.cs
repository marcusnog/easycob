using EasyCob.Core.Composition;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Audit;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Tenancy;
using EasyCob.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyCob.Worker;

/// <summary>Emite as cobranças das assinaturas ativas, uma por ciclo, com antecedência de <see cref="SubscriptionCycle.LeadDays"/> dias.</summary>
public sealed class SubscriptionBiller(IServiceScopeFactory scopeFactory, ILogger<SubscriptionBiller> logger) : BackgroundService
{
    private const string CycleIndexName = "IX_charges_tenant_id_subscription_id_period_date";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (Exception exception) { logger.LogError(exception, "Falha ao emitir cobranças de assinaturas"); }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    public async Task RunAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var tenants = await db.Tenants.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var tenant in tenants)
        {
            try
            {
                await ProcessTenantAsync(tenant, now, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                // Um tenant com problema (ex.: fuso inválido) não pode impedir os demais.
                logger.LogError(exception, "Falha ao emitir cobranças de assinaturas do tenant {TenantId}", tenant.Id);
            }
        }
    }

    private async Task ProcessTenantAsync(Tenant tenant, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var tenantScope = scopeFactory.CreateScope();
        tenantScope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tenant.Id;
        var tenantDb = tenantScope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone)).DateTime);
        var candidates = (await tenantDb.Subscriptions.AsNoTracking()
            .Where(x => x.Status == SubscriptionStatus.Active)
            .Select(x => new { x.Id, x.NextDueDate })
            .ToListAsync(cancellationToken))
            .Where(x => SubscriptionCycle.IsIssuable(x.NextDueDate, today))
            .Select(x => x.Id)
            .ToList();
        foreach (var subscriptionId in candidates)
        {
            // Carrega uma por vez: o ChangeTracker.Clear() após conflito não pode desanexar as demais.
            var subscription = await tenantDb.Subscriptions.SingleAsync(x => x.Id == subscriptionId, cancellationToken);
            var archived = await tenantDb.Customers
                .AnyAsync(x => x.Id == subscription.CustomerId && x.ArchivedAt != null, cancellationToken);
            if (archived)
            {
                logger.LogInformation("Assinatura {SubscriptionId} ignorada: cliente arquivado", subscription.Id);
                continue;
            }
            try
            {
                while (subscription.Status == SubscriptionStatus.Active && SubscriptionCycle.IsIssuable(subscription.NextDueDate, today))
                {
                    // Guarda de fim: nunca emite ciclo posterior ao término da assinatura.
                    if (subscription.EndDate is { } endDate && subscription.NextDueDate > endDate)
                    {
                        subscription.Status = SubscriptionStatus.Finished;
                        break;
                    }
                    await ChargeIssuer.StageAsync(tenantDb, tenant.Id, new ChargeDraft(
                        subscription.CustomerId, subscription.Description, subscription.Amount,
                        subscription.NextDueDate, 1, subscription.Id, subscription.NextDueDate), now, cancellationToken);
                    tenantDb.AuditEvents.Add(new AuditEvent
                    {
                        ActorId = "sistema",
                        Action = "subscription.charge-generated",
                        EntityType = nameof(Subscription),
                        EntityId = subscription.Id.ToString()
                    });
                    subscription.NextDueDate = SubscriptionCycle.Next(subscription.NextDueDate, subscription.DayOfMonth);
                    if (subscription.EndDate is { } end && subscription.NextDueDate > end)
                        subscription.Status = SubscriptionStatus.Finished;
                }
                await tenantDb.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: CycleIndexName })
            {
                // Outra réplica já emitiu o ciclo: não é erro.
                tenantDb.ChangeTracker.Clear();
                logger.LogInformation("Ciclo da assinatura {SubscriptionId} já emitido; seguindo", subscriptionId);
            }
            catch (DbUpdateException exception)
            {
                tenantDb.ChangeTracker.Clear();
                logger.LogError(exception, "Falha ao salvar cobranças da assinatura {SubscriptionId}: {Reason}", subscriptionId, exception.InnerException?.Message ?? exception.Message);
            }
        }
    }
}
