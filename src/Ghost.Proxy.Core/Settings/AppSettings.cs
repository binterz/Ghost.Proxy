using Ghost.Proxy.Core.Certificates;

namespace Ghost.Proxy.Core.Settings;

/// <summary>
/// Single-row, database-backed overrides for runtime-tunable settings. A null field
/// means "inherit" — consumers fall back to appsettings/environment, then code defaults.
/// Secrets (connection strings, tokens, PFX password) and startup-only settings
/// (execution mode, challenge type, TLS listener, storage paths) are deliberately
/// not stored here; they remain configuration-driven.
/// </summary>
public class AppSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public int? RenewalThresholdDays { get; set; }

    public int? ReconcileIntervalMinutes { get; set; }

    public AcmeServer? AcmeServer { get; set; }

    public string? AcmeDirectoryUrl { get; set; }

    public string? AcmeContactEmail { get; set; }

    public string? Dns01Zone { get; set; }

    public int? Dns01TtlSeconds { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}