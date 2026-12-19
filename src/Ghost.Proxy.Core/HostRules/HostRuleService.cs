using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Proxying;

namespace Ghost.Proxy.Core.HostRules;

public class HostRuleService(
    IDbContextFactory<GhostProxyDbContext> dbFactory,
    ProxyConfigManager configManager,
    ILogger<HostRuleService> logger)
{
    public async Task<IReadOnlyList<HostRule>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.HostRules.AsNoTracking()
            .OrderBy(r => r.Hostname)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);
    }

    public async Task<HostRule> AddAsync(HostRule rule, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.HostRules.Add(rule);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);

        logger.LogInformation(
            "Host rule added: {Hostname} -> {TargetAddress} ({Id}).",
            rule.Hostname, rule.TargetAddress, rule.Id);

        return rule;
    }

    public async Task<bool> UpdateAsync(Guid id, HostRule changes, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            logger.LogWarning("Host rule update failed: rule {Id} not found.", id);
            return false;
        }

        rule.Hostname = changes.Hostname;
        rule.PathPrefix = changes.PathPrefix;
        rule.TargetAddress = changes.TargetAddress;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);

        logger.LogInformation(
            "Host rule updated: {Id} ({Hostname} -> {TargetAddress}).",
            rule.Id, rule.Hostname, rule.TargetAddress);

        return true;
    }

    public async Task<bool> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            logger.LogWarning("Host rule {Id} not found for enable/disable.", id);
            return false;
        }

        rule.Enabled = enabled;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);

        logger.LogInformation("Host rule {Id} {Action}.", id, enabled ? "enabled" : "disabled");
        return true;
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            logger.LogWarning("Host rule removal failed: rule {Id} not found.", id);
            return false;
        }

        db.HostRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);

        logger.LogInformation("Host rule removed: {Id} ({Hostname}).", id, rule.Hostname);
        return true;
    }

    private async Task ReloadAsync(GhostProxyDbContext db, CancellationToken ct)
    {
        var rules = await db.HostRules.AsNoTracking().ToListAsync(ct);
        configManager.Reload(rules);
    }
}