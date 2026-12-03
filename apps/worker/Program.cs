using Amazon;
using Amazon.SQS;
using EasyCob.Core.Data;
using EasyCob.Core.Tenancy;
using EasyCob.Worker;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
var whatsAppEnabled = builder.Configuration.GetValue("WhatsApp:Enabled", true);
if (builder.Environment.IsProduction())
    foreach (var key in whatsAppEnabled ? new[] { "AWS:QueueUrl", "WhatsApp:AccessToken" } : new[] { "AWS:QueueUrl" })
        if (string.IsNullOrWhiteSpace(builder.Configuration[key]) || builder.Configuration[key]!.Contains("CHANGE_ME", StringComparison.Ordinal))
            throw new InvalidOperationException($"{key} não configurado.");
var connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres não configurada.");
var queueUrl = builder.Configuration["AWS:QueueUrl"]
    ?? throw new InvalidOperationException("AWS:QueueUrl não configurada.");

builder.Services.AddScoped<TenantContext>();
builder.Services.AddDbContext<EasyCobDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient(RegionEndpoint.GetBySystemName(builder.Configuration["AWS:Region"] ?? "sa-east-1")));
builder.Services.AddHostedService(sp => new OutboxPublisher(
    sp.GetRequiredService<IServiceScopeFactory>(),
    sp.GetRequiredService<IAmazonSQS>(),
    sp.GetRequiredService<ILogger<OutboxPublisher>>(),
    queueUrl));
if (whatsAppEnabled)
{
    var alertUrl = builder.Configuration["Alerts:FailureUrl"];
    var alertSecret = builder.Configuration["Alerts:Secret"];
    if (!string.IsNullOrWhiteSpace(alertUrl) && (!Uri.TryCreate(alertUrl, UriKind.Absolute, out var alertUri) ||
        (alertUri.Scheme != Uri.UriSchemeHttps && !(builder.Environment.IsDevelopment() && alertUri.IsLoopback && alertUri.Scheme == Uri.UriSchemeHttp))))
        throw new InvalidOperationException("Alerts:FailureUrl deve usar HTTPS (HTTP local apenas em Development).");
    if (!string.IsNullOrWhiteSpace(alertUrl) && (string.IsNullOrWhiteSpace(alertSecret) || alertSecret.Contains("CHANGE_ME", StringComparison.Ordinal)))
        throw new InvalidOperationException("Alerts:Secret não configurado.");
    var whatsAppToken = builder.Configuration["WhatsApp:AccessToken"]
        ?? throw new InvalidOperationException("WhatsApp:AccessToken não configurado.");
    builder.Services.AddHttpClient("alerts", client => client.Timeout = TimeSpan.FromSeconds(5))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    if (!string.IsNullOrWhiteSpace(alertUrl))
        builder.Services.AddHostedService(sp => new FailureAlertPublisher(sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ILogger<FailureAlertPublisher>>(), alertUrl, alertSecret!));
    builder.Services.AddHttpClient("whatsapp", client =>
    {
        client.BaseAddress = new Uri("https://graph.facebook.com/");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Authorization = new("Bearer", whatsAppToken);
    });
    builder.Services.AddHostedService(sp => new WhatsAppDispatcher(
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<IHttpClientFactory>(),
        sp.GetRequiredService<ILogger<WhatsAppDispatcher>>(),
        builder.Configuration["WhatsApp:GraphVersion"] ?? "v23.0"));
}
builder.Services.AddHostedService(sp => new SqsConsumer(
    sp.GetRequiredService<IServiceScopeFactory>(),
    sp.GetRequiredService<IAmazonSQS>(),
    sp.GetRequiredService<ILogger<SqsConsumer>>(),
    queueUrl));
builder.Services.AddHostedService<OverdueUpdater>();

var host = builder.Build();
host.Run();
