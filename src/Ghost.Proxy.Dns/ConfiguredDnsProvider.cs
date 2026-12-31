using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Settings;
using Ghost.Proxy.Dns.Cloudflare;
using Ghost.Proxy.Dns.Technitium;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Dns;

/// <summary>
/// Resolves the active <see cref="IDnsProvider"/> from the database-backed DNS settings on
/// each use, so the provider and its credentials can be changed through the management UI
/// without a restart. The resolved instance is cached until the settings change, preserving
/// provider-internal caches (Technitium token, Cloudflare zone lookups).
/// </summary>
public sealed class ConfiguredDnsProvider : IDnsProvider, IDnsRecordManager
{
    private static readonly Uri CloudflareApiBaseAddress = new("https://api.cloudflare.com/client/v4/");

    private readonly DnsSettingsService _settings;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ConfiguredDnsProvider> _logger;
    private readonly object _gate = new();

    private ProviderSnapshot? _snapshot;
    private IDnsProvider? _provider;

    public ConfiguredDnsProvider(
        DnsSettingsService settings,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        _settings = settings;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ConfiguredDnsProvider>();
    }

    public async Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        var provider = await ResolveAsync(cancellationToken);
        await provider.SetTxtRecordsAsync(recordName, values, cancellationToken);
    }

    public async Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        var provider = await ResolveAsync(cancellationToken);
        await provider.DeleteTxtRecordsAsync(recordName, values, cancellationToken);
    }

    public async Task<IReadOnlyList<DnsRecord>> ListRecordsAsync(CancellationToken cancellationToken = default) =>
        await (await ResolveRecordManagerAsync(cancellationToken)).ListRecordsAsync(cancellationToken);

    public async Task CreateRecordAsync(DnsRecordInput record, CancellationToken cancellationToken = default) =>
        await (await ResolveRecordManagerAsync(cancellationToken)).CreateRecordAsync(record, cancellationToken);

    public async Task UpdateRecordAsync(string id, DnsRecordInput record, CancellationToken cancellationToken = default) =>
        await (await ResolveRecordManagerAsync(cancellationToken)).UpdateRecordAsync(id, record, cancellationToken);

    public async Task DeleteRecordAsync(string id, CancellationToken cancellationToken = default) =>
        await (await ResolveRecordManagerAsync(cancellationToken)).DeleteRecordAsync(id, cancellationToken);

    private async Task<IDnsRecordManager> ResolveRecordManagerAsync(CancellationToken cancellationToken)
    {
        var provider = await ResolveAsync(cancellationToken);
        return provider as IDnsRecordManager
            ?? throw new InvalidOperationException("The configured DNS provider does not support record management.");
    }

    private async Task<IDnsProvider> ResolveAsync(CancellationToken cancellationToken)
    {
        var dnsSettings = await _settings.GetAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                "No DNS provider is configured. Open Settings → DNS in the management UI and configure one " +
                "(required for DNS-01 certificate challenges).");

        var snapshot = ProviderSnapshot.From(dnsSettings);

        lock (_gate)
        {
            if (_provider is not null && snapshot.Equals(_snapshot))
                return _provider;

            _provider = Build(dnsSettings);
            _snapshot = snapshot;
            return _provider;
        }
    }

    private IDnsProvider Build(DnsSettings dnsSettings)
    {
        switch (dnsSettings.Provider)
        {
            case DnsProviderType.Technitium:
                var technitium = new TechnitiumOptions
                {
                    ServerUrl = dnsSettings.TechnitiumServerUrl,
                    Token = dnsSettings.TechnitiumToken,
                    User = dnsSettings.TechnitiumUser,
                    Password = dnsSettings.TechnitiumPassword,
                    Zone = dnsSettings.Zone,
                    TtlSeconds = dnsSettings.TtlSeconds,
                };

                _logger.LogInformation("DNS-01 provider: Technitium ({ServerUrl}).", technitium.ServerUrl);

                return new TechnitiumDnsProvider(
                    CreateClient(BuildTechnitiumApiBaseAddress(technitium)),
                    technitium,
                    _loggerFactory.CreateLogger<TechnitiumDnsProvider>());

            case DnsProviderType.Cloudflare:
                var cloudflare = new CloudflareOptions
                {
                    Token = dnsSettings.CloudflareToken,
                    Zone = dnsSettings.Zone,
                    ZoneId = dnsSettings.CloudflareZoneId,
                    TtlSeconds = dnsSettings.TtlSeconds,
                };

                _logger.LogInformation(
                    "DNS-01 provider: Cloudflare (zone: {Zone}).",
                    cloudflare.Zone ?? cloudflare.ZoneId ?? "resolved on first use");

                return new CloudflareDnsProvider(
                    CreateClient(CloudflareApiBaseAddress),
                    cloudflare,
                    _loggerFactory.CreateLogger<CloudflareDnsProvider>());

            default:
                throw new InvalidOperationException($"Unsupported DNS provider '{dnsSettings.Provider}'.");
        }
    }

    private HttpClient CreateClient(Uri baseAddress)
    {
        var client = _httpClientFactory.CreateClient(DnsServiceCollectionExtensions.HttpClientName);
        client.BaseAddress = baseAddress;
        return client;
    }

    private static Uri BuildTechnitiumApiBaseAddress(TechnitiumOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ServerUrl))
            throw new InvalidOperationException(
                "The Technitium DNS provider requires a server URL — set it in Settings → DNS.");

        var url = options.ServerUrl.TrimEnd('/');
        if (!url.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
            url += "/api";

        if (!Uri.TryCreate(url + "/", UriKind.Absolute, out var baseAddress))
            throw new InvalidOperationException(
                $"'{options.ServerUrl}' is not a valid Technitium server URL — fix it in Settings → DNS.");

        return baseAddress;
    }

    private sealed record ProviderSnapshot(
        DnsProviderType Provider,
        string? TechnitiumServerUrl,
        string? TechnitiumToken,
        string? TechnitiumUser,
        string? TechnitiumPassword,
        string? CloudflareToken,
        string? CloudflareZoneId,
        string? Zone,
        int TtlSeconds)
    {
        public static ProviderSnapshot From(DnsSettings settings) => new(
            settings.Provider,
            settings.TechnitiumServerUrl,
            settings.TechnitiumToken,
            settings.TechnitiumUser,
            settings.TechnitiumPassword,
            settings.CloudflareToken,
            settings.CloudflareZoneId,
            settings.Zone,
            settings.TtlSeconds);
    }
}