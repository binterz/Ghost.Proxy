using Ghost.Proxy.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Core.Settings;

public sealed class SettingsService(IDbContextFactory<GhostProxyDbContext> dbFactory, ILogger<SettingsService> logger)
{
    public async Task<AppSettings?> GetOverridesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.AppSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == AppSettings.SingletonId, cancellationToken);
    }

    public async Task<AppSettings> GetAsync(CancellationToken cancellationToken = default) =>
        await GetOverridesAsync(cancellationToken) ?? new AppSettings();

    public async Task<AppSettings> SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var existing = await db.AppSettings.FindAsync([AppSettings.SingletonId], cancellationToken);
        settings.Id = AppSettings.SingletonId;
        settings.UpdatedAt = DateTime.UtcNow;

        if (existing is null)
            db.AppSettings.Add(settings);
        else
            db.Entry(existing).CurrentValues.SetValues(settings);

        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Application settings saved.");
        return settings;
    }

    public async Task<bool> ResetAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var existing = await db.AppSettings.FindAsync([AppSettings.SingletonId], cancellationToken);
        if (existing is null)
            return false;

        db.AppSettings.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Application settings overrides cleared.");
        return true;
    }
}