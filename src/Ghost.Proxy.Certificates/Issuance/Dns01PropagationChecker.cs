using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Issuance;

public interface IDnsTxtRecordResolver
{
    Task<bool> ContainsTxtRecordAsync(string recordName, string value, CancellationToken cancellationToken = default);
}

public sealed class CloudflareDnsTxtRecordResolver(HttpClient httpClient) : IDnsTxtRecordResolver
{
    private static readonly Uri DnsOverHttpsEndpoint = new("https://cloudflare-dns.com/dns-query");

    public async Task<bool> ContainsTxtRecordAsync(string recordName, string value, CancellationToken cancellationToken = default)
    {
        var uri = new Uri(
            $"{DnsOverHttpsEndpoint}?name={Uri.EscapeDataString(recordName)}&type=TXT");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/dns-json");

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
            return false;

        return answers.EnumerateArray().Any(answer =>
            answer.TryGetProperty("type", out var type) && type.GetInt32() == 16 &&
            answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String &&
            NormalizeTxtValue(data.GetString()!).Equals(value, StringComparison.Ordinal));
    }

    private static string NormalizeTxtValue(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length < 2 || normalized[0] != '"' || normalized[^1] != '"')
            return normalized;

        return normalized[1..^1]
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
    }
}

public sealed class Dns01PropagationChecker
{
    private const int CheckCount = 6;
    private readonly IDnsTxtRecordResolver _resolver;
    private readonly ILogger<Dns01PropagationChecker> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public Dns01PropagationChecker(IDnsTxtRecordResolver resolver, ILogger<Dns01PropagationChecker> logger)
        : this(resolver, logger, Task.Delay)
    {
    }

    internal Dns01PropagationChecker(
        IDnsTxtRecordResolver resolver,
        ILogger<Dns01PropagationChecker> logger,
        Func<TimeSpan, CancellationToken, Task> delayAsync)
    {
        _resolver = resolver;
        _logger = logger;
        _delayAsync = delayAsync;
    }

    public async Task EnsureVisibleAsync(string recordName, string value, CancellationToken cancellationToken = default)
    {
        Exception? lastError = null;

        for (var attempt = 1; attempt <= CheckCount; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (await _resolver.ContainsTxtRecordAsync(recordName, value, cancellationToken))
                    return;

                lastError = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            if (attempt == CheckCount)
                break;

            var delay = TimeSpan.FromSeconds(1 << (attempt - 1));
            _logger.LogInformation(
                "DNS-01 TXT record '{RecordName}' is not yet visible to public DNS (check {Attempt}/{CheckCount}); retrying in {Delay}.",
                recordName,
                attempt,
                CheckCount,
                delay);
            await _delayAsync(delay, cancellationToken);
        }

        var message = lastError is null
            ? $"The DNS-01 TXT record '{recordName}' was not visible through Cloudflare public DNS (1.1.1.1) after {CheckCount} checks. Verify that the challenge zone is publicly delegated and that the TXT record is present."
            : $"The DNS-01 TXT record '{recordName}' could not be checked through Cloudflare public DNS (1.1.1.1) after {CheckCount} checks: {lastError.Message}";
        throw new DnsTxtPropagationException(message, lastError);
    }
}

public sealed class DnsTxtPropagationException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);