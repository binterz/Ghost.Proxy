using Ghost.Proxy.Components;
using Ghost.Proxy.Certificates;
using Ghost.Proxy.Certificates.Hosting;
using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.HostRules;
using Ghost.Proxy.Core.Observability;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Proxying;
using Ghost.Proxy.Dns;
using Ghost.Proxy.Middleware;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using Serilog;
using Serilog.Events;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) =>
{
    configuration
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "Ghost.Proxy")
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}");

    // Optional Seq sink — enabled when Serilog:Seq:ServerUrl is set (see services/seq).
    var seqServerUrl = context.Configuration["Serilog:Seq:ServerUrl"];
    if (!string.IsNullOrWhiteSpace(seqServerUrl))
    {
        var apiKey = context.Configuration["Serilog:Seq:ApiKey"];
        configuration.WriteTo.Seq(
            seqServerUrl,
            apiKey: string.IsNullOrWhiteSpace(apiKey) ? null : apiKey);
    }
});

// OpenTelemetry metrics — runtime/HTTP/ASP.NET Core instrumentation plus the app's own
// meter. The OTLP exporter is opt-in: set Observability:Otlp:Endpoint (e.g. the bundled
// collector at http://ghost-proxy-otelcol:4318) to push metrics; when unset the meters
// are still collected but nothing is exported. See services/observability.
var otlpEndpoint = builder.Configuration["Observability:Otlp:Endpoint"];

builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics =>
    {
        metrics
            .AddRuntimeInstrumentation()
            .AddHttpClientInstrumentation()
            .AddAspNetCoreInstrumentation()
            .AddMeter(GhostProxyMetrics.MeterName);

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            metrics.AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(otlpEndpoint);
                options.Protocol = OtlpExportProtocol.HttpProtobuf;
            });
        }
    });

builder.Services.AddGhostProxyPersistence(builder.Configuration);

builder.Services.AddSingleton<ProxyConfigManager>();
builder.Services.AddSingleton<IProxyConfigProvider>(sp =>
    sp.GetRequiredService<ProxyConfigManager>().ConfigProvider);
builder.Services.AddSingleton<HostRuleService>();

builder.Services.AddReverseProxy();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var certificateOptions = builder.Configuration
    .GetSection(CertificateOptions.SectionName)
    .Get<CertificateOptions>() ?? new CertificateOptions();

builder.Services.AddGhostCertificateIssuance(builder.Configuration);
builder.Services.AddGhostCertificateExecution(builder.Configuration);

builder.Services.AddGhostProxyDns();

if (certificateOptions.Tls.Enabled)
{
    builder.Services.AddSingleton<SniCertificateSelector>();
    builder.Services.AddHostedService<CertificateTlsRefreshHostedService>();
}

IServiceProvider? appServices = null;

if (certificateOptions.Tls.Enabled)
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(certificateOptions.Tls.Port, listenOptions =>
        {
            listenOptions.UseHttps(httpsOptions =>
            {
                httpsOptions.ServerCertificateSelector = (_, hostname) =>
                    appServices?.GetRequiredService<SniCertificateSelector>().Select(hostname);
            });
        });
    });
}

var app = builder.Build();
appServices = app.Services;

app.Logger.LogInformation(
    "Ghost.Proxy starting - certificate mode: {Mode}, challenge: {ChallengeType}, ACME server: {AcmeServer}, TLS termination: {Tls}.",
    certificateOptions.Mode,
    certificateOptions.Challenge.Type,
    certificateOptions.Acme.Server,
    certificateOptions.Tls.Enabled ? $"enabled on port {certificateOptions.Tls.Port}" : "disabled");

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<GhostProxyDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.MigrateAsync();

    var rules = await db.HostRules.AsNoTracking().ToListAsync();
    scope.ServiceProvider.GetRequiredService<ProxyConfigManager>().Reload(rules);
}

app.UseAntiforgery();

if (certificateOptions.Challenge.Type == CertificateChallengeType.Http01)
    app.UseMiddleware<AcmeHttp01ChallengeMiddleware>();

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapReverseProxy();

app.MapGet("/_ghost/rules", async (HostRuleService service, CancellationToken ct) =>
    Results.Ok(await service.ListAsync(ct)));

app.MapPost("/_ghost/rules", async (HostRuleService service, CreateHostRule request, CancellationToken ct) =>
{
    var rule = new HostRule
    {
        Hostname = request.Hostname,
        PathPrefix = request.PathPrefix,
        TargetAddress = request.TargetAddress
    };
    var created = await service.AddAsync(rule, ct);
    return Results.Created($"/_ghost/rules/{created.Id}", created);
});

app.MapPut("/_ghost/rules/{id:guid}", async (HostRuleService service, Guid id, CreateHostRule request, CancellationToken ct) =>
{
    var rule = new HostRule
    {
        Hostname = request.Hostname,
        PathPrefix = request.PathPrefix,
        TargetAddress = request.TargetAddress
    };
    return await service.UpdateAsync(id, rule, ct) ? Results.NoContent() : Results.NotFound();
});

app.MapDelete("/_ghost/rules/{id:guid}", async (HostRuleService service, Guid id, CancellationToken ct) =>
    await service.RemoveAsync(id, ct) ? Results.NoContent() : Results.NotFound());

app.MapGet("/_ghost/certificates", async (CertificateService service, CancellationToken ct) =>
    Results.Ok(await service.GetAllAsync(ct)));

app.MapPost("/_ghost/certificates", async (CertificateService service, ICertificateWorkPublisher publisher, CreateCertificate request, CancellationToken ct) =>
{
    ManagedCertificate certificate;
    try
    {
        certificate = await service.RequestAsync(request.Hostname, ct);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }

    await publisher.PublishAsync(
        new CertificateWorkItem(CertificateWorkActions.Issue, certificate.Id, DateTimeOffset.UtcNow),
        ct);

    return Results.Created($"/_ghost/certificates/{certificate.Id}", certificate);
});

app.MapPost("/_ghost/certificates/{id:guid}/retry", async (CertificateService service, ICertificateWorkPublisher publisher, Guid id, CancellationToken ct) =>
{
    if (await service.GetAsync(id, ct) is null)
        return Results.NotFound();

    if (!await service.ForceRetryAsync(id, ct))
        return Results.Conflict(new { error = "Certificate issuance is already in progress." });

    await publisher.PublishAsync(
        new CertificateWorkItem(CertificateWorkActions.Issue, id, DateTimeOffset.UtcNow),
        ct);

    return Results.NoContent();
});

app.MapDelete("/_ghost/certificates/{id:guid}", async (CertificateService service, Guid id, CancellationToken ct) =>
    await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

// Certificate request/issuance history. The per-certificate route intentionally does not 404 on
// an unknown/deleted id — history outlives the certificate row, so past events stay reviewable.
app.MapGet("/_ghost/certificate-history", async (CertificateHistoryService history, CancellationToken ct) =>
    Results.Ok(await history.GetRecentAsync(cancellationToken: ct)));

app.MapGet("/_ghost/certificates/{id:guid}/history", async (CertificateHistoryService history, Guid id, CancellationToken ct) =>
    Results.Ok(await history.GetForCertificateAsync(id, ct)));

app.Run();

public record CreateHostRule(string Hostname, string? PathPrefix, string TargetAddress);

public record CreateCertificate(string Hostname);