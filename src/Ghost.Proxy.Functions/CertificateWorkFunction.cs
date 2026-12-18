using System.Text.Json;
using Ghost.Proxy.Certificates;
using Ghost.Proxy.Certificates.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Functions;

public sealed class CertificateWorkFunction
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly CertificateWorker _worker;
    private readonly ILogger<CertificateWorkFunction> _logger;

    public CertificateWorkFunction(CertificateWorker worker, ILogger<CertificateWorkFunction> logger)
    {
        _worker = worker;
        _logger = logger;
    }

    [Function("CertificateWorkTrigger")]
    public async Task Run(
        [ServiceBusTrigger("%CertificateWorkQueue%", Connection = "ServiceBusConnection")] string message,
        CancellationToken cancellationToken)
    {
        CertificateWorkItem? workItem;

        try
        {
            workItem = JsonSerializer.Deserialize<CertificateWorkItem>(message, SerializerOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Received a malformed certificate work item; skipping.");
            return;
        }

        if (workItem is null)
        {
            _logger.LogWarning("Received an empty certificate work item; skipping.");
            return;
        }

        _logger.LogInformation(
            "Processing certificate work item '{Action}' for certificate '{CertificateId}'.",
            workItem.Action,
            workItem.CertificateId);

        await _worker.ProcessWorkItemAsync(workItem, cancellationToken);
    }
}