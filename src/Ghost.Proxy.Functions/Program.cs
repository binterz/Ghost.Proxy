using Ghost.Proxy.Certificates;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Dns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureServices((context, services) =>
    {
        var configuration = context.Configuration;

        services.AddGhostProxyPersistence(configuration);
        services.AddGhostCertificateIssuance(configuration);
        services.AddGhostProxyDns();
    })
    .Build();

await host.RunAsync();