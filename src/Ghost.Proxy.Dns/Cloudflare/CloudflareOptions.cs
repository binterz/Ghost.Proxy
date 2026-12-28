namespace Ghost.Proxy.Dns.Cloudflare;

/// <summary>
/// Cloudflare connection settings, resolved from the database-backed DNS settings on each use.
/// </summary>
public class CloudflareOptions
{
    public string? Token { get; set; }

    public string? Zone { get; set; }

    public string? ZoneId { get; set; }

    public int TtlSeconds { get; set; }
}