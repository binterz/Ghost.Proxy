using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Dns.Cloudflare;

public sealed class CloudflareDnsProvider : IDnsProvider
{
    private const int AutomaticTtl = 1;

    private readonly HttpClient _httpClient;
    private readonly CloudflareOptions _options;
    private readonly ILogger<CloudflareDnsProvider> _logger;
    private readonly ConcurrentDictionary<string, string> _zoneIds = new(StringComparer.OrdinalIgnoreCase);

    public CloudflareDnsProvider(
        HttpClient httpClient,
        CloudflareOptions options,
        ILogger<CloudflareDnsProvider> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    public async Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);
        RequireToken();

        var zoneId = await ResolveZoneIdAsync(cancellationToken);
        var ttlSeconds = _options.TtlSeconds;

        var existing = await GetRecordsAsync(zoneId, recordName, cancellationToken);

        var body = new Dictionary<string, object>
        {
            ["posts"] = values.Select(value => (object)new Dictionary<string, object>
            {
                ["name"] = recordName,
                ["type"] = "TXT",
                ["content"] = value,
                ["ttl"] = ttlSeconds > 0 ? ttlSeconds : AutomaticTtl,
            }).ToList(),
        };

        if (existing.Count > 0)
            body["deletes"] = existing.Select(record => (object)new Dictionary<string, object> { ["id"] = record.Id }).ToList();

        await PostAsync($"zones/{Uri.EscapeDataString(zoneId)}/dns_records/batch", body, cancellationToken);
    }

    public async Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);
        RequireToken();

        var zoneId = await ResolveZoneIdAsync(cancellationToken);

        var records = await GetRecordsAsync(zoneId, recordName, cancellationToken);
        var wanted = values.Select(NormalizeContent).ToHashSet(StringComparer.Ordinal);
        var ids = records
            .Where(record => wanted.Contains(NormalizeContent(record.Content)))
            .Select(record => record.Id)
            .ToList();

        if (ids.Count == 0)
            return;

        await PostAsync($"zones/{Uri.EscapeDataString(zoneId)}/dns_records/batch", new Dictionary<string, object>
        {
            ["deletes"] = ids.Select(id => (object)new Dictionary<string, object> { ["id"] = id }).ToList(),
        }, cancellationToken);
    }

    private async Task<string> ResolveZoneIdAsync(CancellationToken cancellationToken)
    {
        var zoneName = _options.Zone;

        if (string.IsNullOrWhiteSpace(zoneName))
        {
            if (!string.IsNullOrWhiteSpace(_options.ZoneId))
                return _options.ZoneId;

            throw new CloudflareDnsException(
                "Cloudflare: Zone or ZoneId must be configured — set them in Settings → DNS.");
        }

        if (_zoneIds.TryGetValue(zoneName, out var cached))
            return cached;

        var root = await GetAsync($"zones?name={Uri.EscapeDataString(zoneName)}", cancellationToken);

        var zoneId = root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array
            ? result.EnumerateArray()
                .Select(zone => zone.TryGetProperty("id", out var id) ? id.GetString() : null)
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id))
            : null;

        if (string.IsNullOrWhiteSpace(zoneId))
            throw new CloudflareDnsException($"Cloudflare zone '{zoneName}' was not found for this account.");

        _zoneIds[zoneName] = zoneId;
        _logger.LogInformation("Resolved Cloudflare zone '{Zone}' to zone id '{ZoneId}'.", zoneName, zoneId);

        return zoneId;
    }

    private async Task<List<CloudflareDnsRecord>> GetRecordsAsync(string zoneId, string recordName, CancellationToken cancellationToken)
    {
        var query = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records" +
            $"?name={Uri.EscapeDataString(recordName)}&type=TXT";

        var root = await GetAsync(query, cancellationToken);

        var records = new List<CloudflareDnsRecord>();
        if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in result.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var content = item.TryGetProperty("content", out var contentElement) ? contentElement.GetString() : null;
                records.Add(new CloudflareDnsRecord(id, content));
            }
        }

        return records;
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {RequireToken()}");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        return await EnsureSuccessAsync(response, path, cancellationToken);
    }

    private async Task PostAsync(string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {RequireToken()}");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        _ = await EnsureSuccessAsync(response, path, cancellationToken);
    }

    private static async Task<JsonElement> EnsureSuccessAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new CloudflareDnsException($"Cloudflare API call '{path}' failed with HTTP {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement.Clone();

        if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            throw new CloudflareDnsException($"Cloudflare API call '{path}' failed: {ExtractErrors(root, body)}");

        return root;
    }

    private static string ExtractErrors(JsonElement root, string fallback)
    {
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            var messages = errors.EnumerateArray()
                .Select(error => error.TryGetProperty("message", out var message) ? message.GetString() : null)
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .ToList();

            if (messages.Count > 0)
                return string.Join("; ", messages);
        }

        return fallback;
    }

    private string RequireToken()
    {
        if (string.IsNullOrWhiteSpace(_options.Token))
            throw new CloudflareDnsException(
                "Cloudflare: an API token must be configured — set it in Settings → DNS.");

        return _options.Token;
    }

    private static void Validate(string recordName, IReadOnlyList<string> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordName);

        if (values.Count == 0)
            throw new ArgumentException("At least one TXT value is required.", nameof(values));
    }

    private static string NormalizeContent(string? content) => content?.Trim().Trim('"').Trim() ?? string.Empty;

    private sealed record CloudflareDnsRecord(string Id, string? Content);
}