using Ghost.Proxy.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ghost.Proxy.Core.Tests;

internal sealed class TestDbContextFactory(DbContextOptions<GhostProxyDbContext> options) : IDbContextFactory<GhostProxyDbContext>
{
    public GhostProxyDbContext CreateDbContext() => new(options);

    public Task<GhostProxyDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new GhostProxyDbContext(options));
}

internal static class TestDatabase
{
    public static string CreatePath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.db");

    public static void Delete(string dbPath)
    {
        foreach (var path in new[] { dbPath, $"{dbPath}-shm", $"{dbPath}-wal" })
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}