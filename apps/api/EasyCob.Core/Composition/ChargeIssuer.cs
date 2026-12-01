using System.Text.Json;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Audit;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Messaging;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Core.Composition;

/// <summary>Dados já validados para emitir uma cobrança.</summary>
public sealed record ChargeDraft(
    Guid CustomerId,
    string Description,
    decimal Amount,
    DateOnly FirstDueDate,
    int Installments,
    Guid? SubscriptionId = null,
    DateOnly? PeriodDate = null);

/// <summary>
/// Emissão de cobrança compartilhada pelo endpoint e pelas assinaturas. Fica fora de <c>Modules.*</c>
/// porque compõe Billing, Messaging e Audit.
/// </summary>
public static class ChargeIssuer
{
    /// <summary>
    /// Adiciona ao contexto a cobrança, as parcelas, a conversa (se necessária), as mensagens da régua e o evento
    /// <c>billing.charge-created.v1</c>. Não valida, não audita e não chama <c>SaveChangesAsync</c>: quem chama decide.
    /// </summary>
    public static async Task<Charge> StageAsync(EasyCobDbContext db, Guid tenantId, ChargeDraft draft, DateTimeOffset now, CancellationToken ct)
    {
        var charge = new Charge
        {
            CustomerId = draft.CustomerId,
            Description = draft.Description.Trim(),
            Amount = draft.Amount,
            DueDate = draft.FirstDueDate,
            SubscriptionId = draft.SubscriptionId,
            PeriodDate = draft.PeriodDate
        };
        db.Charges.Add(charge);
        var installments = InstallmentSchedule.Create(charge.Id, charge.Amount, draft.Installments, draft.FirstDueDate);
        db.Installments.AddRange(installments);
        // Mesmo destinatário do envio manual: contato com opt-in, telefone e sem opt-out, em ordem estável.
        var (phone, _) = await MessageRecipient.ResolveAsync(db, tenantId, draft.CustomerId, ct);
        if (phone is not null)
        {
            // Procura primeiro na unidade de trabalho atual: ciclos acumulados criam a conversa uma única vez.
            var conversation = db.Conversations.Local.FirstOrDefault(x => x.CustomerId == draft.CustomerId)
                ?? await db.Conversations.FirstOrDefaultAsync(x => x.CustomerId == draft.CustomerId, ct);
            if (conversation is null)
            {
                conversation = new Conversation { CustomerId = draft.CustomerId, LastMessageAt = now };
                db.Conversations.Add(conversation);
            }
            var rules = await db.CollectionRules.Where(x => x.Active).ToListAsync(ct);
            var timeZoneId = await db.Tenants.Where(x => x.Id == tenantId).Select(x => x.TimeZone).SingleAsync(ct);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            foreach (var installment in installments)
            {
                foreach (var rule in rules)
                {
                    var scheduledAt = CollectionSchedule.ScheduledAt(installment.DueDate, rule.DaysOffset, zone);
                    if (scheduledAt <= now) continue;
                    db.Messages.Add(new Message
                    {
                        ConversationId = conversation.Id,
                        ChargeId = charge.Id,
                        InstallmentId = installment.Id,
                        CollectionRuleId = rule.Id,
                        Origin = MessageOrigin.Rule,
                        MessageTemplateId = rule.MessageTemplateId,
                        Recipient = phone,
                        ScheduledAt = scheduledAt
                    });
                }
            }
        }
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "billing.charge-created.v1",
            Payload = JsonSerializer.Serialize(new { charge.Id, charge.CustomerId, charge.Amount, charge.DueDate, charge.SubscriptionId })
        });
        return charge;
    }
}
