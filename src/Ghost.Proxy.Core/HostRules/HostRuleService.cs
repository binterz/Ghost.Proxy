using Microsoft.EntityFrameworkCore;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Proxying;

namespace Ghost.Proxy.Core.HostRules;

public class HostRuleService(IDbContextFactory<GhostProxyDbContext> dbFactory, ProxyConfigManager configManager)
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
        return rule;
    }

    public async Task<bool> UpdateAsync(Guid id, HostRule changes, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            return false;
        }

        rule.Hostname = changes.Hostname;
        rule.PathPrefix = changes.PathPrefix;
        rule.TargetAddress = changes.TargetAddress;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);
        return true;
    }

    public async Task<bool> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            return false;
        }

        rule.Enabled = enabled;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);
        return true;
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.HostRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            return false;
        }

        db.HostRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(db, ct);
        return true;
    }

    private async Task ReloadAsync(GhostProxyDbContext db, CancellationToken ct)
    {
        var rules = await db.HostRules.AsNoTracking().ToListAsync(ct);
        configManager.Reload(rules);
    }
}
