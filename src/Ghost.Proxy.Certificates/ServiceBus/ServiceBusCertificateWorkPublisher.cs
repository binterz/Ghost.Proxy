using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.ServiceBus;

public sealed class ServiceBusCertificateWorkPublisher : ICertificateWorkPublisher
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ServiceBusSender _sender;

    public ServiceBusCertificateWorkPublisher(ServiceBusSender sender) =>
        _sender = sender;

    public async Task PublishAsync(CertificateWorkItem workItem, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(workItem, SerializerOptions);
        await _sender.SendMessageAsync(
            new ServiceBusMessage(payload) { ContentType = "application/json" },
            cancellationToken);
    }
}

public static class ServiceBusCertificateWorkServiceCollectionExtensions
{
    public static IServiceCollection AddGhostCertificateServiceBusWork(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CertificateOptions>(configuration.GetSection(CertificateOptions.SectionName));

        var options = configuration.GetSection(CertificateOptions.SectionName).Get<CertificateOptions>() ?? new CertificateOptions();
        Validate(options.ServiceBus);

        services.AddSingleton(serviceProvider =>
            new ServiceBusClient(serviceProvider.GetRequiredService<IOptions<CertificateOptions>>().Value.ServiceBus.ConnectionString!));

        services.AddSingleton(serviceProvider =>
        {
            var queueName = serviceProvider.GetRequiredService<IOptions<CertificateOptions>>().Value.ServiceBus.QueueName!;
            return serviceProvider.GetRequiredService<ServiceBusClient>().CreateSender(queueName);
        });

        services.AddSingleton<ICertificateWorkPublisher, ServiceBusCertificateWorkPublisher>();

        return services;
    }

    private static void Validate(CertificateServiceBusOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException($"{CertificateOptions.SectionName}:ServiceBus:ConnectionString must be configured for AzureFunction mode.");

        if (string.IsNullOrWhiteSpace(options.QueueName))
            throw new InvalidOperationException($"{CertificateOptions.SectionName}:ServiceBus:QueueName must be configured for AzureFunction mode.");
    }
}