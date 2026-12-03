using EasyCob.Core.Composition;
using EasyCob.Core.Data;
using EasyCob.Core.Modules.Billing;
using EasyCob.Core.Modules.Messaging;
using EasyCob.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace EasyCob.Api.Endpoints;

internal static class MessagingEndpoints
{
    public static void MapMessaging(this WebApplication app)
    {
        var templates = app.MapGroup("/message-templates").RequireAuthorization();
        templates.MapGet("/fields", () => TemplateFields.All);
        templates.MapGet("/", async (EasyCobDbContext db, CancellationToken ct) =>
            await db.MessageTemplates.OrderBy(x => x.Name).ThenByDescending(x => x.Version).ToListAsync(ct));
        templates.MapPost("/", async (TemplateRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.MetaTemplateId) || string.IsNullOrWhiteSpace(request.Language))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["template"] = ["Nome, template Meta e idioma são obrigatórios."] });
            var parameters = request.Parameters ?? [];
            var bodyPreview = string.IsNullOrWhiteSpace(request.BodyPreview) ? null : request.BodyPreview.Trim();
            if (bodyPreview is { Length: > 1024 }) return Invalid("bodyPreview", "Texto de referência deve ter até 1024 caracteres.");
            var parametersError = TemplateRenderer.Validate(parameters, bodyPreview);
            if (parametersError is not null) return Invalid("parameters", parametersError);
            var version = await db.MessageTemplates.Where(x => x.Name == request.Name.Trim()).MaxAsync(x => (int?)x.Version, ct) ?? 0;
            var template = new MessageTemplate
            {
                Name = request.Name.Trim(),
                MetaTemplateId = request.MetaTemplateId.Trim(),
                Language = request.Language.Trim(),
                Parameters = [.. parameters],
                BodyPreview = bodyPreview,
                Version = version + 1
            };
            db.MessageTemplates.Add(template);
            db.Audit(http.User, "message-template.created", nameof(MessageTemplate), template.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/message-templates/{template.Id}", new { template.Id, template.Version });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));

        var rules = app.MapGroup("/collection-rules").RequireAuthorization();
        rules.MapGet("/", async (EasyCobDbContext db, CancellationToken ct) =>
            await db.CollectionRules.OrderBy(x => x.DaysOffset).ToListAsync(ct));
        rules.MapPost("/", async (RuleRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return Invalid("name", "Nome é obrigatório.");
            if (request.DaysOffset is < -365 or > 365) return Invalid("daysOffset", "Intervalo deve estar entre -365 e 365 dias.");
            if (!await db.MessageTemplates.AnyAsync(x => x.Id == request.MessageTemplateId, ct)) return Invalid("messageTemplateId", "Template não encontrado.");
            var rule = new CollectionRule { Name = request.Name.Trim(), MessageTemplateId = request.MessageTemplateId, DaysOffset = request.DaysOffset };
            db.CollectionRules.Add(rule);
            db.Audit(http.User, "collection-rule.created", nameof(CollectionRule), rule.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/collection-rules/{rule.Id}", new { rule.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
        rules.MapPut("/{id:guid}/active", async (Guid id, ActiveRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var rule = await db.CollectionRules.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (rule is null) return Results.NotFound();
            rule.Active = request.Active;
            db.Audit(http.User, request.Active ? "collection-rule.activated" : "collection-rule.deactivated", nameof(CollectionRule), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));

        var messages = app.MapGroup("/messages").RequireAuthorization();
        messages.MapGet("/", async (MessageStatus? status, Guid? customerId, int? page, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var query = db.Messages.AsQueryable();
            if (http.User.IsInRole("Collector"))
            {
                var customers = PortfolioEndpoints.VisibleCustomers(http, db);
                query = query.Where(x => db.Conversations.Any(c => c.Id == x.ConversationId && customers.Any(u => u.Id == c.CustomerId)));
            }
            if (status.HasValue) query = query.Where(x => x.Status == status);
            if (customerId is not null) query = query.Where(x => db.Conversations.Any(c => c.Id == x.ConversationId && c.CustomerId == customerId));
            return await query.OrderByDescending(x => x.CreatedAt).Skip((Math.Max(page ?? 1, 1) - 1) * 50).Take(50)
                .Select(x => new
                {
                    x.Id,
                    x.ChargeId,
                    x.InstallmentId,
                    x.Status,
                    x.Origin,
                    x.ScheduledAt,
                    x.SentAt,
                    x.Attempts,
                    x.FailureCode,
                    x.CancelReason,
                    // db.Charges tem o filtro global de tenant: cobrança de outro tenant nunca aparece.
                    ChargeDescription = db.Charges.Where(c => c.Id == x.ChargeId).Select(c => c.Description).FirstOrDefault(),
                    InstallmentNumber = db.Installments.Where(i => i.Id == x.InstallmentId).Select(i => (int?)i.Number).FirstOrDefault(),
                    InstallmentCount = x.InstallmentId == null ? (int?)null : db.Installments.Count(i => i.ChargeId == x.ChargeId),
                    TemplateName = db.MessageTemplates.Where(t => t.Id == x.MessageTemplateId).Select(t => t.Name).FirstOrDefault(),
                    TemplateVersion = db.MessageTemplates.Where(t => t.Id == x.MessageTemplateId).Select(t => (int?)t.Version).FirstOrDefault()
                }).ToListAsync(ct);
        });
        messages.MapPost("/preview", async (ManualMessageRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var customers = PortfolioEndpoints.VisibleCustomers(http, db);
            if (!await db.Charges.AnyAsync(x => x.Id == request.ChargeId && customers.Any(c => c.Id == x.CustomerId), ct)) return Results.NotFound();
            var prepared = await PrepareManualAsync(request, tenant, db, ct);
            if (prepared.Failure is not null) return prepared.Failure;
            var template = prepared.Template!;
            var rendered = TemplateRenderer.Render(template.Parameters, prepared.Context!.Values);
            return Results.Ok(new
            {
                installmentId = prepared.Context.InstallmentId,
                parameters = template.Parameters.Select((field, i) => new { field, value = rendered[i] }),
                text = template.BodyPreview is null ? null : TemplateRenderer.Preview(template.BodyPreview, rendered),
                ineligibleReason = prepared.Context.IneligibleReason ?? prepared.RecipientReason
            });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));
        messages.MapPost("/manual", async (ManualMessageRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, CancellationToken ct) =>
        {
            var customers = PortfolioEndpoints.ManagedCustomers(http, db);
            if (!await db.Charges.AnyAsync(x => x.Id == request.ChargeId && customers.Any(c => c.Id == x.CustomerId), ct)) return Results.NotFound();
            var key = http.Request.Headers["Idempotency-Key"].ToString().Trim();
            if (key.Length > 64) return Invalid("Idempotency-Key", "Idempotency-Key deve ter até 64 caracteres.");
            if (key.Length != 0)
            {
                await MessageSendLock.AcquireForKeyAsync(db, tenant.TenantId, key, ct);
                var existingId = await db.Messages.Where(x => x.IdempotencyKey == key && x.ChargeId == request.ChargeId).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
                if (existingId is { } same) return Results.Accepted($"/messages/{same}", new { id = same });
                if (await db.Messages.AnyAsync(x => x.IdempotencyKey == key, ct)) return Results.Conflict(new { error = "Chave já utilizada." });
            }

            var prepared = await PrepareManualAsync(request, tenant, db, ct);
            if (prepared.Failure is not null) return prepared.Failure;
            var context = prepared.Context!;
            var reason = context.IneligibleReason ?? prepared.RecipientReason;
            if (reason is not null || prepared.Phone is null) return Results.UnprocessableEntity(new { reason });

            var message = await TryScheduleAsync(db, tenant.TenantId, request.ChargeId, context, request.MessageTemplateId, prepared.Phone,
                MessageOrigin.Manual, DateTimeOffset.UtcNow, key.Length == 0 ? null : key, ct);
            if (message is null) return Results.Conflict(new { error = "Já existe mensagem para esta parcela e template." });
            db.Audit(http.User, "message.manual-sent", nameof(Message), message.Id);
            await db.SaveChangesAsync(ct);
            return Results.Accepted($"/messages/{message.Id}", new { id = message.Id });
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance", "Collector"));
        messages.MapPost("/bulk", async (BulkMessageRequest request, HttpContext http, TenantContext tenant, EasyCobDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var chargeIds = (request.ChargeIds ?? []).Distinct().Order().ToList();
            if (chargeIds.Count is 0 or > 200) return Invalid("chargeIds", "Informe de 1 a 200 cobranças.");
            if (!await db.MessageTemplates.AnyAsync(x => x.Id == request.MessageTemplateId, ct)) return Results.NotFound();

            var spacing = TimeSpan.FromSeconds(Math.Max(0, config.GetValue("Messaging:BulkSpacingSeconds", 2)));
            var today = await TenantTodayAsync(tenant, db, ct);
            var customers = PortfolioEndpoints.ManagedCustomers(http, db);
            var overdue = (await db.Charges.Where(x => chargeIds.Contains(x.Id) && x.Status == ChargeStatus.Overdue && customers.Any(c => c.Id == x.CustomerId)).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            var start = DateTimeOffset.UtcNow;
            var scheduledCount = 0;
            var results = new List<BulkItemResult>();
            foreach (var chargeId in chargeIds)
            {
                var context = overdue.Contains(chargeId)
                    ? await ChargeMessageContext.LoadAsync(db, tenant.TenantId, chargeId, null, today, ct)
                    : null;
                if (context is null)
                {
                    results.Add(new(chargeId, "invalid", null, null));
                    continue;
                }
                var (phone, recipientReason) = await MessageRecipient.ResolveAsync(db, tenant.TenantId, context.CustomerId, ct);
                var reason = context.IneligibleReason ?? recipientReason;
                if (reason is not null || phone is null)
                {
                    results.Add(new(chargeId, "skipped", reason, null));
                    continue;
                }
                var message = await TryScheduleAsync(db, tenant.TenantId, chargeId, context, request.MessageTemplateId, phone,
                    MessageOrigin.Bulk, start + scheduledCount * spacing, null, ct);
                if (message is null)
                {
                    results.Add(new(chargeId, "skipped", "duplicate", null));
                    continue;
                }
                scheduledCount++;
                // Persiste a cada item para que a conversa recém-criada seja reaproveitada por cobranças do mesmo cliente.
                await db.SaveChangesAsync(ct);
                results.Add(new(chargeId, "scheduled", null, message.Id));
            }
            db.Audit(http.User, "message.bulk-sent", nameof(MessageTemplate), request.MessageTemplateId);
            await db.SaveChangesAsync(ct);
            return Results.Ok(results);
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Finance"));
        messages.MapPost("/{id:guid}/retry", async (Guid id, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var message = await db.Messages.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (message is null) return Results.NotFound();
            var customers = PortfolioEndpoints.VisibleCustomers(http, db);
            if (!await db.Conversations.AnyAsync(x => x.Id == message.ConversationId && customers.Any(c => c.Id == x.CustomerId), ct)) return Results.NotFound();
            if (message.Status != MessageStatus.Failed) return Results.Conflict(new { error = "Somente mensagens com falha podem ser reenviadas." });
            message.Status = MessageStatus.Pending;
            message.ScheduledAt = DateTimeOffset.UtcNow;
            message.Attempts = 0;
            message.FailureCode = null;
            db.Audit(http.User, "message.retry-requested", nameof(Message), id);
            await db.SaveChangesAsync(ct);
            return Results.Accepted($"/messages/{id}");
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin", "Collector"));
        messages.MapPost("/{id:guid}/resolve", async (Guid id, ResolveMessageRequest request, HttpContext http, EasyCobDbContext db, CancellationToken ct) =>
        {
            var message = await db.Messages.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (message is null) return Results.NotFound();
            if (message.Status != MessageStatus.Sending) return Results.Conflict(new { error = "Somente entregas ambíguas podem ser reconciliadas." });
            if (request.Sent && string.IsNullOrWhiteSpace(request.ExternalId)) return Invalid("externalId", "ID externo é obrigatório para confirmar envio.");
            message.Status = request.Sent ? MessageStatus.Sent : MessageStatus.Failed;
            message.ExternalId = request.Sent ? request.ExternalId!.Trim() : null;
            message.SentAt = request.Sent ? DateTimeOffset.UtcNow : null;
            message.FailureCode = request.Sent ? null : "delivery-unknown";
            db.Audit(http.User, "message.delivery-reconciled", nameof(Message), id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));
    }

    private sealed record ManualPrepared(
        IResult? Failure, MessageTemplate? Template, ChargeMessageContext? Context, string? Phone, string? RecipientReason);

    /// <summary>Valida cobrança/template/parcela e resolve contexto e destinatário (compartilhado por preview e envio).</summary>
    private static async Task<ManualPrepared> PrepareManualAsync(ManualMessageRequest request, TenantContext tenant, EasyCobDbContext db, CancellationToken ct)
    {
        if (!await db.Charges.AnyAsync(x => x.Id == request.ChargeId, ct)) return new(Results.NotFound(), null, null, null, null);
        var template = await db.MessageTemplates.SingleOrDefaultAsync(x => x.Id == request.MessageTemplateId, ct);
        if (template is null) return new(Results.NotFound(), null, null, null, null);
        var today = await TenantTodayAsync(tenant, db, ct);
        var context = await ChargeMessageContext.LoadAsync(db, tenant.TenantId, request.ChargeId, request.InstallmentId, today, ct);
        if (context is null)
            return request.InstallmentId is null
                ? new(Results.NotFound(), null, null, null, null)
                : new(Invalid("installmentId", "Parcela não pertence a esta cobrança."), null, null, null, null);
        var (phone, recipientReason) = await MessageRecipient.ResolveAsync(db, tenant.TenantId, context.CustomerId, ct);
        return new(null, template, context, phone, recipientReason);
    }

    private static async Task<DateOnly> TenantTodayAsync(TenantContext tenant, EasyCobDbContext db, CancellationToken ct)
    {
        var timeZoneId = await db.Tenants.Where(x => x.Id == tenant.TenantId).Select(x => x.TimeZone).SingleAsync(ct);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)).DateTime);
    }

    /// <summary>
    /// Agenda a mensagem (sem salvar). MSG-023: sob o lock da parcela, retorna null se já há mensagem
    /// Pendente/Enviando agendada para as próximas 24 h, ou Enviada/Entregue/Lida nas últimas 24 h, para a mesma
    /// parcela e template. Lembretes da régua agendados para depois disso não bloqueiam o envio manual/lote; o
    /// dispatcher descarta o que sair depois com o mesmo template em menos de 24 h (motivo "duplicate").
    /// </summary>
    private static async Task<Message?> TryScheduleAsync(
        EasyCobDbContext db, Guid tenantId, Guid chargeId, ChargeMessageContext context, Guid templateId, string phone,
        MessageOrigin origin, DateTimeOffset scheduledAt, string? idempotencyKey, CancellationToken ct)
    {
        await MessageSendLock.AcquireForInstallmentAsync(db, tenantId, chargeId, context.InstallmentId, templateId, ct);
        var now = DateTimeOffset.UtcNow;
        var recentSince = now.AddHours(-24);
        var pendingUntil = now.AddHours(24);
        var duplicate = await db.Messages.AnyAsync(x =>
            x.ChargeId == chargeId && x.InstallmentId == context.InstallmentId && x.MessageTemplateId == templateId
            && (((x.Status == MessageStatus.Pending || x.Status == MessageStatus.Sending) && x.ScheduledAt <= pendingUntil)
                || ((x.Status == MessageStatus.Sent || x.Status == MessageStatus.Delivered || x.Status == MessageStatus.Read)
                    && (x.SentAt ?? x.CreatedAt) >= recentSince)), ct);
        if (duplicate) return null;

        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.CustomerId == context.CustomerId, ct);
        if (conversation is null)
        {
            conversation = new Conversation { CustomerId = context.CustomerId, LastMessageAt = DateTimeOffset.UtcNow };
            db.Conversations.Add(conversation);
        }
        var message = new Message
        {
            ConversationId = conversation.Id,
            ChargeId = chargeId,
            InstallmentId = context.InstallmentId,
            MessageTemplateId = templateId,
            Recipient = phone,
            Origin = origin,
            ScheduledAt = scheduledAt,
            IdempotencyKey = idempotencyKey
        };
        db.Messages.Add(message);
        return message;
    }

    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}

internal sealed record TemplateRequest(string Name, string MetaTemplateId, string Language, List<string>? Parameters, string? BodyPreview);
internal sealed record RuleRequest(string Name, Guid MessageTemplateId, int DaysOffset);
internal sealed record ManualMessageRequest(Guid ChargeId, Guid MessageTemplateId, Guid? InstallmentId);
internal sealed record BulkMessageRequest(Guid MessageTemplateId, List<Guid>? ChargeIds);
internal sealed record BulkItemResult(Guid ChargeId, string Result, string? Reason, Guid? MessageId);
internal sealed record ActiveRequest(bool Active);
internal sealed record ResolveMessageRequest(bool Sent, string? ExternalId);
