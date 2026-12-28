using System.Security.Cryptography;
using Ghost.Proxy.Core.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Core.Settings;

/// <summary>
/// Stores and reads the single-row DNS provider configuration. Secret fields (API tokens
/// and credentials) are encrypted at rest with ASP.NET Core Data Protection, so the database
/// alone never reveals them; non-secret fields (server URL, zone, TTL) are stored as-is.
/// </summary>
public sealed class DnsSettingsService(
    IDbContextFactory<GhostProxyDbContext> dbFactory,
    IDataProtectionProvider dataProtection,
    ILogger<DnsSettingsService> logger)
{
    public async Task<DnsSettings?> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var settings = await db.DnsSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == DnsSettings.SingletonId, cancellationToken);

        return settings is null ? null : Decrypt(settings);
    }

    public async Task<DnsSettings> SaveAsync(DnsSettings settings, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var existing = await db.DnsSettings.FindAsync([DnsSettings.SingletonId], cancellationToken);
        settings.Id = DnsSettings.SingletonId;
        settings.UpdatedAt = DateTime.UtcNow;

        var stored = Encrypt(settings);

        if (existing is null)
            db.DnsSettings.Add(stored);
        else
            db.Entry(existing).CurrentValues.SetValues(stored);

        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("DNS provider settings saved (provider: {Provider}).", settings.Provider);
        return settings;
    }

    public async Task<bool> ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var existing = await db.DnsSettings.FindAsync([DnsSettings.SingletonId], cancellationToken);
        if (existing is null)
            return false;

        db.DnsSettings.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("DNS provider settings cleared.");
        return true;
    }

    private DnsSettings Encrypt(DnsSettings settings) => new()
    {
        Id = settings.Id,
        Provider = settings.Provider,
        TechnitiumServerUrl = settings.TechnitiumServerUrl,
        TechnitiumToken = Protect(settings.TechnitiumToken, nameof(DnsSettings.TechnitiumToken)),
        TechnitiumUser = Protect(settings.TechnitiumUser, nameof(DnsSettings.TechnitiumUser)),
        TechnitiumPassword = Protect(settings.TechnitiumPassword, nameof(DnsSettings.TechnitiumPassword)),
        CloudflareToken = Protect(settings.CloudflareToken, nameof(DnsSettings.CloudflareToken)),
        CloudflareZoneId = settings.CloudflareZoneId,
        Zone = settings.Zone,
        TtlSeconds = settings.TtlSeconds,
        UpdatedAt = settings.UpdatedAt,
    };

    private DnsSettings Decrypt(DnsSettings settings) => new()
    {
        Id = settings.Id,
        Provider = settings.Provider,
        TechnitiumServerUrl = settings.TechnitiumServerUrl,
        TechnitiumToken = Unprotect(settings.TechnitiumToken, nameof(DnsSettings.TechnitiumToken)),
        TechnitiumUser = Unprotect(settings.TechnitiumUser, nameof(DnsSettings.TechnitiumUser)),
        TechnitiumPassword = Unprotect(settings.TechnitiumPassword, nameof(DnsSettings.TechnitiumPassword)),
        CloudflareToken = Unprotect(settings.CloudflareToken, nameof(DnsSettings.CloudflareToken)),
        CloudflareZoneId = settings.CloudflareZoneId,
        Zone = settings.Zone,
        TtlSeconds = settings.TtlSeconds,
        UpdatedAt = settings.UpdatedAt,
    };

    private string? Protect(string? value, string fieldName) =>
        string.IsNullOrEmpty(value) ? value : CreateProtector(fieldName).Protect(value);

    private string? Unprotect(string? value, string fieldName)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        try
        {
            return CreateProtector(fieldName).Unprotect(value);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException(
                $"The DNS settings value '{fieldName}' could not be decrypted: the Data Protection key ring " +
                "does not match the one in use when it was saved. Re-enter the secret in Settings → DNS.",
                ex);
        }
    }

    private IDataProtector CreateProtector(string fieldName) =>
        dataProtection.CreateProtector($"Ghost.Proxy.DnsSettings.{fieldName}");
}