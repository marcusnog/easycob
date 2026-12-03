using System.Net.Http.Json;
using System.Text.Json;
using EasyCob.Core.Composition;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Messaging;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Worker;

public sealed class WhatsAppDispatcher(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    ILogger<WhatsAppDispatcher> logger,
    string graphVersion,
    string? alertUrl = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var message = await ClaimNext(stoppingToken);
                if (message is null) { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); continue; }
                await Send(message, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                // An exception after the POST is delivery-ambiguous. Keep Sending to prevent automatic duplicates.
                logger.LogError(exception, "Falha ambígua no dispatcher do WhatsApp; reconciliação manual necessária");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private async Task<Message?> ClaimNext(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var message = await db.Messages
            .FromSqlRaw("SELECT * FROM messages WHERE status = 0 AND scheduled_at <= now() ORDER BY scheduled_at FOR UPDATE SKIP LOCKED LIMIT 1")
            .IgnoreQueryFilters().SingleOrDefaultAsync(ct);
        if (message is not null)
        {
            message.Status = MessageStatus.Sending;
            message.Attempts++;
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return message;
    }

    public async Task Send(Message claimed, CancellationToken ct, DateTimeOffset? currentTime = null)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        Message message;
        MessageTemplate template;
        IReadOnlyList<string> parameters;
        string phoneNumberId;
        try
        {
            message = await db.Messages.IgnoreQueryFilters().SingleAsync(x => x.Id == claimed.Id, ct);
            var now = currentTime ?? DateTimeOffset.UtcNow;
            var prepared = await PrepareAsync(db, message, now, ct);
            if (prepared is null)
            {
                await db.SaveChangesAsync(ct);
                if (message.Status == MessageStatus.Failed) await NotifyFailureAsync(message, ct);
                // MSG-011: apenas IDs e códigos, nunca telefone ou valores renderizados.
                logger.LogInformation("Mensagem {MessageId} do tenant {TenantId} não enviada: {Status} ({Reason})",
                    message.Id, message.TenantId, message.Status, message.CancelReason ?? message.FailureCode);
                return;
            }

            var zoneId = await db.Tenants.Where(x => x.Id == message.TenantId).Select(x => x.TimeZone).SingleAsync(ct);
            var nextOpening = BusinessHours.NextOpening(now, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
            if (nextOpening > now)
            {
                message.Status = MessageStatus.Pending;
                message.ScheduledAt = nextOpening;
                message.Attempts--;
                await db.SaveChangesAsync(ct);
                return;
            }

            template = await db.MessageTemplates.IgnoreQueryFilters().SingleAsync(x => x.TenantId == message.TenantId && x.Id == message.MessageTemplateId, ct);
            var configuredPhoneNumberId = await db.Tenants.Where(x => x.Id == message.TenantId).Select(x => x.WhatsAppPhoneNumberId).SingleOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(configuredPhoneNumberId))
            {
                message.Status = MessageStatus.Failed;
                message.FailureCode = "phone-number-id-not-configured";
                await db.SaveChangesAsync(ct);
                await NotifyFailureAsync(message, ct);
                return;
            }
            parameters = prepared;
            phoneNumberId = configuredPhoneNumberId;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A Meta ainda não foi chamada: não é ambíguo, volta para a fila com backoff.
            await RecordPrepareErrorAsync(claimed.Id, exception, ct);
            return;
        }

        var response = await httpClientFactory.CreateClient("whatsapp").PostAsJsonAsync(
            $"{graphVersion}/{phoneNumberId}/messages",
            WhatsAppPayload.Build(message.Recipient, template, parameters), ct);
        if (response.IsSuccessStatusCode)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            message.ExternalId = json.RootElement.GetProperty("messages")[0].GetProperty("id").GetString();
            message.Status = MessageStatus.Sent;
            message.SentAt = DateTimeOffset.UtcNow;
            message.FailureCode = null;
        }
        else
        {
            message.FailureCode = $"meta-{(int)response.StatusCode}";
            message.Status = message.Attempts >= 5 ? MessageStatus.Failed : MessageStatus.Pending;
            var now = currentTime ?? DateTimeOffset.UtcNow;
            var retryAt = response.Headers.RetryAfter?.Date ??
                (response.Headers.RetryAfter?.Delta is { } delay ? now.Add(delay) : now);
            message.ScheduledAt = retryAt > now.AddMinutes(Math.Pow(2, message.Attempts))
                ? retryAt : now.AddMinutes(Math.Pow(2, message.Attempts));
            logger.Log(message.Status == MessageStatus.Failed ? LogLevel.Error : LogLevel.Warning,
                "Falha no envio da mensagem {MessageId} do tenant {TenantId}: {FailureCode}, status {Status}",
                message.Id, message.TenantId, message.FailureCode, message.Status);
        }
        await db.SaveChangesAsync(ct);
        if (message.Status == MessageStatus.Failed) await NotifyFailureAsync(message, ct);
    }

    private async Task NotifyFailureAsync(Message message, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(alertUrl))
        {
            try
            {
                using var alert = await httpClientFactory.CreateClient("alerts").PostAsJsonAsync(alertUrl,
                    new { messageId = message.Id, tenantId = message.TenantId, code = message.FailureCode }, ct);
                alert.EnsureSuccessStatusCode();
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError("Falha na entrega do alerta da mensagem {MessageId}: {ExceptionType}", message.Id, exception.GetType().Name);
            }
        }
    }

    private async Task RecordPrepareErrorAsync(Guid messageId, Exception exception, CancellationToken ct)
    {
        // Escopo novo: o contexto anterior pode estar inconsistente e não deve salvar alterações parciais.
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyCobDbContext>();
        var message = await db.Messages.IgnoreQueryFilters().SingleAsync(x => x.Id == messageId, ct);
        message.FailureCode = "prepare-error";
        message.Status = message.Attempts >= 5 ? MessageStatus.Failed : MessageStatus.Pending;
        message.ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(Math.Pow(2, message.Attempts));
        await db.SaveChangesAsync(ct);
        if (message.Status == MessageStatus.Failed) await NotifyFailureAsync(message, ct);
        // MSG-011: apenas IDs e o tipo da exceção (a mensagem da exceção pode conter dados).
        logger.LogWarning("Falha antes do envio da mensagem {MessageId} do tenant {TenantId} ({ExceptionType}); status {Status}",
            message.Id, message.TenantId, exception.GetType().Name, message.Status);
    }

    /// <summary>
    /// Reavalia a elegibilidade (MSG-019) imediatamente antes do envio e renderiza os parâmetros do template
    /// (MSG-020). Retorna null quando a mensagem não deve ser enviada; nesse caso marca <see cref="MessageStatus.Cancelled"/>
    /// com <see cref="Message.CancelReason"/> ou <see cref="MessageStatus.Failed"/> com <see cref="Message.FailureCode"/>.
    /// Não salva: quem chama persiste as alterações.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> PrepareAsync(EasyCobDbContext db, Message message, DateTimeOffset now, CancellationToken ct)
    {
        var template = await db.MessageTemplates.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.TenantId == message.TenantId && x.Id == message.MessageTemplateId, ct);

        Guid customerId;
        IReadOnlyDictionary<string, string> values;
        if (message.ChargeId is not { } chargeId)
        {
            // Mensagem sem cobrança (legado): só é enviável se o template não tiver campos.
            if (template.Parameters.Count != 0) return Fail(message, "context-unavailable");
            var conversationCustomerId = await db.Conversations.IgnoreQueryFilters()
                .Where(x => x.TenantId == message.TenantId && x.Id == message.ConversationId)
                .Select(x => (Guid?)x.CustomerId)
                .SingleOrDefaultAsync(ct);
            if (conversationCustomerId is not { } conversationCustomer) return Fail(message, "context-unavailable");
            customerId = conversationCustomer;
            values = new Dictionary<string, string>();
        }
        else
        {
            var timeZone = await db.Tenants.Where(x => x.Id == message.TenantId).Select(x => x.TimeZone).SingleAsync(ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime);
            var context = await ChargeMessageContext.LoadAsync(db, message.TenantId, chargeId, message.InstallmentId, today, ct);
            if (context is null) return Fail(message, "context-unavailable");
            if (context.IneligibleReason is not null) return Cancel(message, context.IneligibleReason);
            customerId = context.CustomerId;
            values = context.Values;
        }

        // Contato destinatário: opt-out registrado prevalece; sem contato com opt-in não há envio.
        var contacts = await db.Contacts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == message.TenantId && x.CustomerId == customerId && x.Phone == message.Recipient)
            .ToListAsync(ct);
        if (contacts.Any(x => x.OptOutAt is not null)) return Cancel(message, "opt-out");
        if (!contacts.Any(x => x.WhatsAppOptIn)) return Cancel(message, "no-opt-in");

        // MSG-019/MSG-023: a mesma parcela e template já saiu nas últimas 24 h (ex.: envio manual antes do
        // lembrete da régua). Sem parcela, compara cobrança + template com parcela nula.
        if (message.ChargeId is { } sentChargeId)
        {
            var recentSince = now.AddHours(-24);
            var alreadySent = await db.Messages.IgnoreQueryFilters().AsNoTracking().AnyAsync(x =>
                x.TenantId == message.TenantId && x.Id != message.Id && x.ChargeId == sentChargeId
                && x.InstallmentId == message.InstallmentId && x.MessageTemplateId == message.MessageTemplateId
                && (x.Status == MessageStatus.Sent || x.Status == MessageStatus.Delivered || x.Status == MessageStatus.Read)
                && x.SentAt >= recentSince, ct);
            if (alreadySent) return Cancel(message, "duplicate");
        }

        var rendered = TemplateRenderer.Render(template.Parameters, values);
        message.RenderedParameters = [.. rendered];
        return rendered;
    }

    private static IReadOnlyList<string>? Cancel(Message message, string reason)
    {
        message.Status = MessageStatus.Cancelled;
        message.CancelReason = reason;
        return null;
    }

    private static IReadOnlyList<string>? Fail(Message message, string code)
    {
        message.Status = MessageStatus.Failed;
        message.FailureCode = code;
        return null;
    }
}
