using Azure.Identity;
using Ghost.Proxy.Core.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ghost.Proxy.Core.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Shared Data Protection application name — the Host and the Functions executor must use
    /// the same name (and key ring) so both can read the DNS settings secrets.
    /// </summary>
    public const string DataProtectionApplicationName = "Ghost.Proxy";

    public static IServiceCollection AddGhostProxyPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("GhostProxy");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:GhostProxy must be configured with a MySQL connection string " +
                "(for example: Server=localhost;Port=3306;Database=ghost_proxy;User Id=ghost;Password=...).");

        services.AddGhostProxyDataProtection(configuration);

        services.AddDbContextFactory<GhostProxyDbContext>(options => options.UseMySQL(connectionString));

        services.AddSingleton<SettingsService>();
        services.AddSingleton<DnsSettingsService>();
        return services;
    }

    /// <summary>
    /// Configures the ASP.NET Core Data Protection key ring used to protect the DNS settings
    /// secrets. The storage strategy is configuration-driven: a file system directory (the
    /// default — keep it on durable storage away from the database) or Azure Blob Storage,
    /// optionally with the key ring keys wrapped by Azure Key Vault.
    /// </summary>
    public static IServiceCollection AddGhostProxyDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var builder = services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName);

        var providerName = configuration["Secrets:KeyRing:Provider"];
        var provider = string.IsNullOrWhiteSpace(providerName)
            ? KeyRingProvider.FileSystem
            : Enum.TryParse<KeyRingProvider>(providerName.Trim(), ignoreCase: true, out var parsed)
                ? parsed
                : throw new InvalidOperationException(
                    $"Unknown Secrets:KeyRing:Provider '{providerName}'. Valid values: {string.Join(", ", Enum.GetNames<KeyRingProvider>())}.");

        switch (provider)
        {
            case KeyRingProvider.FileSystem:
                var path = configuration["Secrets:KeyRing:Path"];
                if (string.IsNullOrWhiteSpace(path))
                    throw new InvalidOperationException(
                        "Secrets:KeyRing:Path must be set when Secrets:KeyRing:Provider is 'FileSystem'. Point it at " +
                        "durable storage that no database client can read (for example /data/secrets/keys) — losing " +
                        "the key ring makes stored DNS secrets undecryptable.");
                builder.PersistKeysToFileSystem(new DirectoryInfo(path));
                break;

            case KeyRingProvider.AzureBlob:
                var blobConnectionString = configuration["Secrets:KeyRing:AzureBlob:ConnectionString"];
                if (!string.IsNullOrWhiteSpace(blobConnectionString))
                {
                    var containerName = configuration["Secrets:KeyRing:AzureBlob:ContainerName"]
                        ?? throw new InvalidOperationException(
                            "Secrets:KeyRing:AzureBlob:ContainerName must be set when using Secrets:KeyRing:AzureBlob:ConnectionString.");
                    var blobName = configuration["Secrets:KeyRing:AzureBlob:BlobName"]
                        ?? throw new InvalidOperationException(
                            "Secrets:KeyRing:AzureBlob:BlobName must be set when using Secrets:KeyRing:AzureBlob:ConnectionString.");
                    builder.PersistKeysToAzureBlobStorage(blobConnectionString, containerName, blobName);
                }
                else
                {
                    var url = configuration["Secrets:KeyRing:AzureBlob:Url"]
                        ?? throw new InvalidOperationException(
                            "Secrets:KeyRing:AzureBlob:Url (or ConnectionString) must be set when Secrets:KeyRing:Provider is 'AzureBlob'.");
                    builder.PersistKeysToAzureBlobStorage(new Uri(url), new DefaultAzureCredential());
                }
                break;

            default:
                throw new InvalidOperationException($"Unsupported key ring provider '{provider}'.");
        }

        var keyVaultKeyIdentifier = configuration["Secrets:KeyRing:AzureKeyVault:KeyIdentifier"];
        if (!string.IsNullOrWhiteSpace(keyVaultKeyIdentifier))
            builder.ProtectKeysWithAzureKeyVault(keyVaultKeyIdentifier, new DefaultAzureCredential());

        return services;
    }
}

public enum KeyRingProvider
{
    FileSystem = 0,

    AzureBlob = 1,
}