using EasyCob.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Core.Composition;

/// <summary>
/// Serializa envios concorrentes (Idempotency-Key e duplicidade MSG-023) com advisory locks do Postgres
/// escopados à transação corrente da requisição; são liberados no commit/rollback.
/// </summary>
public static class MessageSendLock
{
    /// <summary>Trava por tenant + Idempotency-Key. Chamar antes de consultar a chave.</summary>
    public static Task AcquireForKeyAsync(EasyCobDbContext db, Guid tenantId, string key, CancellationToken ct) =>
        AcquireAsync(db, $"{tenantId}|key|{key}", ct);

    /// <summary>Trava por tenant + cobrança + parcela + template. Chamar antes da consulta de duplicidade.</summary>
    public static Task AcquireForInstallmentAsync(
        EasyCobDbContext db, Guid tenantId, Guid chargeId, Guid? installmentId, Guid templateId, CancellationToken ct) =>
        AcquireAsync(db, $"{tenantId}|{chargeId}|{installmentId?.ToString() ?? "none"}|{templateId}", ct);

    // Só Postgres: com o provedor InMemory (testes) não há transação nem lock, então é um no-op.
    private static async Task AcquireAsync(EasyCobDbContext db, string resource, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))", ct);
    }
}
