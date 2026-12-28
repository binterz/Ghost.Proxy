using Ghost.Proxy.Certificates.Hosting;
using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Certificates.Storage;
using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Tests;

public class CertificateServiceCollectionExtensionsTests
{
    [Fact]
    public void Issuance_DefaultConfig_RegistersCoreServicesAndHttp01Handler()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        Assert.IsType<CertesCertificateIssuer>(provider.GetRequiredService<ICertificateIssuer>());
        Assert.IsType<FileCertificateStore>(provider.GetRequiredService<ICertificateStore>());
        Assert.IsType<InMemoryHttp01ChallengeStore>(provider.GetRequiredService<IHttp01ChallengeStore>());
        Assert.NotNull(provider.GetRequiredService<CertificateService>());
        Assert.NotNull(provider.GetRequiredService<CertificateWorker>());

        var handlers = provider.GetServices<IAcmeChallengeHandler>().ToList();
        var handler = Assert.Single(handlers);
        Assert.IsType<Http01ChallengeHandler>(handler);
    }

    [Fact]
    public void Issuance_Dns01Configured_RegistersDnsHandler()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Certificates:Challenge:Type"] = "Dns01",
        });

        provider.GetRequiredService<FakeDnsProvider>();

        var handler = Assert.Single(provider.GetServices<IAcmeChallengeHandler>());
        Assert.IsType<Dns01ChallengeHandler>(handler);
    }

    [Fact]
    public void Execution_HostedService_RegistersReconcilerAndLocalPublisher()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Certificates:Mode"] = "HostedService",
        });

        Assert.IsType<LocalCertificateWorkPublisher>(provider.GetRequiredService<ICertificateWorkPublisher>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is CertificateHostedService);
    }

    [Fact]
    public void Execution_Disabled_RegistersNullPublisherOnly()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Certificates:Mode"] = "Disabled",
        });

        Assert.IsType<NullCertificateWorkPublisher>(provider.GetRequiredService<ICertificateWorkPublisher>());
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), s => s is CertificateHostedService);
    }

    [Fact]
    public void Execution_AzureFunction_WithHttp01_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Certificates:Mode"] = "AzureFunction",
            ["Certificates:Challenge:Type"] = "Http01",
        }));

        Assert.Contains("Dns01", exception.Message);
    }

    [Fact]
    public async Task Execution_AzureFunction_WithDns01_RegistersServiceBusPublisher()
    {
        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Certificates:Mode"] = "AzureFunction",
            ["Certificates:Challenge:Type"] = "Dns01",
            ["Certificates:ServiceBus:ConnectionString"] =
                "Endpoint=sb://di-test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=dGVzdA==",
            ["Certificates:ServiceBus:QueueName"] = "certificate-work",
        });

        Assert.IsType<ServiceBusCertificateWorkPublisher>(provider.GetRequiredService<ICertificateWorkPublisher>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is CertificateWorkPublishHostedService);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        // Persistence is registered for DI completeness (CertificateService resolves the
        // DbContext factory); nothing here connects to the database.
        settings["ConnectionStrings:GhostProxy"] =
            "Server=localhost;Port=3306;Database=ghost_di_tests;User Id=ghost;Password=not-real";
        settings["Secrets:KeyRing:Path"] = Path.Combine(Path.GetTempPath(), "ghost-proxy-di-tests-keys");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGhostProxyPersistence(configuration);
        services.AddSingleton<FakeDnsProvider>();
        services.AddSingleton<IDnsProvider>(sp => sp.GetRequiredService<FakeDnsProvider>());
        services.AddGhostCertificateIssuance(configuration);
        services.AddGhostCertificateExecution(configuration);

        return services.BuildServiceProvider();
    }
}