using Ghost.Proxy.Components;
using Ghost.Proxy.Certificates;
using Ghost.Proxy.Certificates.Hosting;
using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.HostRules;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Proxying;
using Ghost.Proxy.Dns.Technitium;
using Ghost.Proxy.Middleware;
using Microsoft.EntityFrameworkCore;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("GhostProxy")
    ?? "Data Source=ghost-proxy.db";

builder.Services.AddGhostProxyPersistence(connectionString);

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

if (certificateOptions.Challenge.Type == CertificateChallengeType.Dns01)
    builder.Services.AddGhostProxyTechnitiumDns(builder.Configuration);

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

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<GhostProxyDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.EnsureCreatedAsync();

    // EnsureCreated is a no-op for databases that already exist, so tables added after
    // the first release need an explicit guard to keep existing installs upgradeable.
    await db.Database.ExecuteSqlRawAsync(Schema.AppSettingsTableSql);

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

app.MapDelete("/_ghost/certificates/{id:guid}", async (CertificateService service, Guid id, CancellationToken ct) =>
    await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

app.Run();

public record CreateHostRule(string Hostname, string? PathPrefix, string TargetAddress);

public record CreateCertificate(string Hostname);

file static class Schema
{
    // Mirrors the EF Core mapping for AppSettings (see GhostProxyDbContext.OnModelCreating);
    // kept in sync manually because the app bootstraps with EnsureCreated rather than migrations.
    public static string AppSettingsTableSql { get; } = """
        CREATE TABLE IF NOT EXISTS "AppSettings" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_AppSettings" PRIMARY KEY,
            "RenewalThresholdDays" INTEGER NULL,
            "ReconcileIntervalMinutes" INTEGER NULL,
            "AcmeServer" INTEGER NULL,
            "AcmeDirectoryUrl" TEXT NULL,
            "AcmeContactEmail" TEXT NULL,
            "Dns01Zone" TEXT NULL,
            "Dns01TtlSeconds" INTEGER NULL,
            "UpdatedAt" TEXT NOT NULL
        );
        """;
}