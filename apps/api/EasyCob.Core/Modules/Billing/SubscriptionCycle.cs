namespace EasyCob.Core.Modules.Billing;

/// <summary>Regras de ciclo mensal das assinaturas (BIL-004).</summary>
public static class SubscriptionCycle
{
    /// <summary>Antecedência, em dias, com que a cobrança é emitida antes do vencimento.</summary>
    public const int LeadDays = 5;

    /// <summary>
    /// Próximo vencimento: mês seguinte ao de <paramref name="nextDueDate"/>, com o dia configurado
    /// ajustado ao último dia do mês. Não deriva do dia já ajustado, para que 31 → 28 → 31 se preserve.
    /// </summary>
    public static DateOnly Next(DateOnly nextDueDate, int dayOfMonth)
    {
        var firstOfNext = new DateOnly(nextDueDate.Year, nextDueDate.Month, 1).AddMonths(1);
        var day = Math.Min(dayOfMonth, DateTime.DaysInMonth(firstOfNext.Year, firstOfNext.Month));
        return new DateOnly(firstOfNext.Year, firstOfNext.Month, day);
    }

    /// <summary>Verdadeiro quando a cobrança do vencimento já pode ser emitida (hoje &gt;= vencimento - LeadDays).</summary>
    public static bool IsIssuable(DateOnly nextDueDate, DateOnly today) => today >= nextDueDate.AddDays(-LeadDays);
}
