namespace Ghost.Proxy.Core.HostRules;

public class HostRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Hostname { get; set; } = string.Empty;

    public string? PathPrefix { get; set; }

    public string TargetAddress { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
