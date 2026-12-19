using Ghost.Proxy.Core.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ghost.Proxy.Core.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddGhostProxyPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddDbContextFactory<GhostProxyDbContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton<SettingsService>();
        return services;
    }
}