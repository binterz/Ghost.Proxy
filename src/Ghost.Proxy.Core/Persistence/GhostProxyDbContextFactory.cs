using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ghost.Proxy.Core.Persistence;

/// <summary>
/// Design-time factory used only by the EF Core tooling (<c>dotnet ef</c>) so it can create the
/// <see cref="GhostProxyDbContext"/> and diff the model without running the host. The runtime
/// composition root wires the context through <c>AddGhostProxyPersistence</c> instead. Migration
/// scaffolding never opens a connection, so the fallback connection string below is a placeholder;
/// set <c>ConnectionStrings__GhostProxy</c> when running <c>dotnet ef database …</c> commands.
/// </summary>
public sealed class GhostProxyDbContextFactory : IDesignTimeDbContextFactory<GhostProxyDbContext>
{
    public GhostProxyDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__GhostProxy")
            ?? "Server=localhost;Port=3306;Database=ghost_proxy;User Id=ghost;Password=design-time-only";

        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseMySQL(connectionString)
            .Options;

        return new GhostProxyDbContext(options);
    }
}