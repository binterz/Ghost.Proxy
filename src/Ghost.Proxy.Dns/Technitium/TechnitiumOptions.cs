namespace Ghost.Proxy.Dns.Technitium;

/// <summary>
/// Technitium connection settings, resolved from the database-backed DNS settings on each use.
/// </summary>
public class TechnitiumOptions
{
    public string? ServerUrl { get; set; }

    public string? Token { get; set; }

    public string? User { get; set; }

    public string? Password { get; set; }

    public string? Zone { get; set; }

    public int TtlSeconds { get; set; }
}