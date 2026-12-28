using Ghost.Proxy.Core.Dns;

namespace Ghost.Proxy.Core.Settings;

/// <summary>
/// Single-row, database-backed DNS provider configuration for DNS-01 challenges, selected
/// and edited through the management UI. Secret fields (API tokens and credentials) are
/// encrypted at rest with ASP.NET Core Data Protection — see <see cref="DnsSettingsService"/>.
/// </summary>
public class DnsSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public DnsProviderType Provider { get; set; } = DnsProviderType.Technitium;

    public string? TechnitiumServerUrl { get; set; }

    public string? TechnitiumToken { get; set; }

    public string? TechnitiumUser { get; set; }

    public string? TechnitiumPassword { get; set; }

    public string? CloudflareToken { get; set; }

    public string? CloudflareZoneId { get; set; }

    public string? Zone { get; set; }

    public int TtlSeconds { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}