using Ghost.Proxy.Certificates;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Dns.Technitium;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureServices((context, services) =>
    {
        var configuration = context.Configuration;

        var connectionString = configuration.GetConnectionString("GhostProxy")
            ?? "Data Source=ghost-proxy.db";

        services.AddGhostProxyPersistence(connectionString);
        services.AddGhostCertificateIssuance(configuration);

        var certificateOptions = configuration
            .GetSection(CertificateOptions.SectionName)
            .Get<CertificateOptions>() ?? new CertificateOptions();

        if (certificateOptions.Challenge.Type == CertificateChallengeType.Dns01)
            services.AddGhostProxyTechnitiumDns(configuration);
    })
    .Build();

await host.RunAsync();