namespace Ghost.Proxy.Dns.Technitium;

public class TechnitiumOptions
{
    public const string SectionName = "Dns:Technitium";

    public string? ServerUrl { get; set; }

    public string? Token { get; set; }

    public string? User { get; set; }

    public string? Password { get; set; }

    public string? Zone { get; set; }

    public int TtlSeconds { get; set; }
}