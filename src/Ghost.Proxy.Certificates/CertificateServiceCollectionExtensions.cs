using Ghost.Proxy.Certificates.Hosting;
using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Certificates.Storage;
using Ghost.Proxy.Core.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ghost.Proxy.Certificates;

public static class CertificateServiceCollectionExtensions
{
    public static IServiceCollection AddGhostCertificateIssuance(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CertificateOptions>(configuration.GetSection(CertificateOptions.SectionName));

        var options = configuration.GetSection(CertificateOptions.SectionName).Get<CertificateOptions>() ?? new CertificateOptions();

        services.AddHttpClient<IDnsTxtRecordResolver, CloudflareDnsTxtRecordResolver>(client =>
            client.Timeout = TimeSpan.FromSeconds(5));
        services.AddTransient<Dns01PropagationChecker>();
        services.AddSingleton<ICertificateIssuer, CertesCertificateIssuer>();
        services.AddSingleton<ICertificateStore, FileCertificateStore>();
        services.AddSingleton<IHttp01ChallengeStore, InMemoryHttp01ChallengeStore>();
        services.AddSingleton<CertificateHistoryService>();
        services.AddSingleton<CertificateService>();
        services.AddSingleton<CertificateWorker>();
        services.AddSingleton<GhostProxyMetrics>();

        if (options.Challenge.Type == CertificateChallengeType.Dns01)
            services.AddSingleton<IAcmeChallengeHandler, Dns01ChallengeHandler>();
        else
            services.AddSingleton<IAcmeChallengeHandler, Http01ChallengeHandler>();

        return services;
    }

    public static IServiceCollection AddGhostCertificateExecution(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(CertificateOptions.SectionName).Get<CertificateOptions>() ?? new CertificateOptions();

        switch (options.Mode)
        {
            case CertificateExecutionMode.Disabled:
                services.AddSingleton<ICertificateWorkPublisher, NullCertificateWorkPublisher>();
                break;

            case CertificateExecutionMode.HostedService:
                services.AddSingleton<ICertificateWorkPublisher, LocalCertificateWorkPublisher>();
                services.AddHostedService<CertificateHostedService>();
                break;

            case CertificateExecutionMode.AzureFunction:
                if (options.Challenge.Type == CertificateChallengeType.Http01)
                    throw new InvalidOperationException(
                        $"{CertificateOptions.SectionName}:Challenge:Type 'Http01' cannot run in '{CertificateExecutionMode.AzureFunction}' mode " +
                        "because the challenge must be served by the proxy host. Use 'Dns01' or switch Mode to 'HostedService'.");

                services.AddGhostCertificateServiceBusWork(configuration);
                services.AddHostedService<CertificateWorkPublishHostedService>();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(CertificateOptions), options.Mode, "Unknown certificate execution mode.");
        }

        return services;
    }
}