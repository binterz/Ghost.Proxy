using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Dns.Cloudflare;

public sealed class CloudflareDnsProvider : IDnsProvider, IDnsRecordManager
{
    private const int AutomaticTtl = 1;
    private const int RecordsPerPage = 100;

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

        var existing = await GetTxtRecordsAsync(zoneId, recordName, cancellationToken);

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

        var records = await GetTxtRecordsAsync(zoneId, recordName, cancellationToken);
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

    public async Task<IReadOnlyList<DnsRecord>> ListRecordsAsync(CancellationToken cancellationToken = default)
    {
        RequireToken();
        var zoneId = await ResolveZoneIdAsync(cancellationToken);
        var records = new List<DnsRecord>();

        for (var page = 1; ; page++)
        {
            var root = await GetAsync(
                $"zones/{Uri.EscapeDataString(zoneId)}/dns_records?per_page={RecordsPerPage}&page={page}",
                cancellationToken);
            var result = root.TryGetProperty("result", out var resultElement) && resultElement.ValueKind == JsonValueKind.Array
                ? resultElement.EnumerateArray().ToArray()
                : [];

            records.AddRange(result.Select(item => ParseDnsRecord(item, zoneId)));

            var totalPages = root.TryGetProperty("result_info", out var resultInfo) &&
                resultInfo.TryGetProperty("total_pages", out var pages) && pages.TryGetInt32(out var parsedPages)
                    ? parsedPages
                    : result.Length < RecordsPerPage ? page : page + 1;
            if (page >= totalPages)
                break;
        }

        return records;
    }

    public async Task CreateRecordAsync(DnsRecordInput record, CancellationToken cancellationToken = default)
    {
        ValidateRecord(record);
        RequireToken();
        var zoneId = await ResolveZoneIdAsync(cancellationToken);
        await SendJsonAsync(
            HttpMethod.Post,
            $"zones/{Uri.EscapeDataString(zoneId)}/dns_records",
            BuildRecordBody(record),
            cancellationToken);
    }

    public async Task UpdateRecordAsync(string id, DnsRecordInput record, CancellationToken cancellationToken = default)
    {
        ValidateRecord(record);
        RequireToken();
        var zoneId = await ResolveZoneIdAsync(cancellationToken);
        var recordId = ParseScopedRecordId(id, zoneId);
        var existing = await GetAsync(
            $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}",
            cancellationToken);
        var existingRecord = ParseDnsRecord(
            existing.TryGetProperty("result", out var result) ? result : default,
            zoneId);

        if (!existingRecord.IsEditable || !string.Equals(existingRecord.Type, record.Type, StringComparison.OrdinalIgnoreCase))
            throw new CloudflareDnsException("The selected DNS record is no longer editable or its type has changed. Reload the DNS records and try again.");

        var body = BuildRecordBody(record);
        if (existingRecord.Proxied is not null)
            body["proxied"] = record.Proxied ?? existingRecord.Proxied.Value;

        await SendJsonAsync(
            HttpMethod.Patch,
            $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}",
            body,
            cancellationToken);
    }

    public async Task DeleteRecordAsync(string id, CancellationToken cancellationToken = default)
    {
        RequireToken();
        var zoneId = await ResolveZoneIdAsync(cancellationToken);
        var recordId = ParseScopedRecordId(id, zoneId);
        var current = await GetAsync(
            $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}",
            cancellationToken);
        var record = ParseDnsRecord(current.TryGetProperty("result", out var result) ? result : default, zoneId);
        if (!record.IsEditable)
            throw new CloudflareDnsException("The selected DNS record is read-only and cannot be deleted from this editor.");

        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}");
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {RequireToken()}");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        _ = await EnsureSuccessAsync(response, request.RequestUri!.ToString(), cancellationToken);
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

    private async Task<List<CloudflareDnsRecord>> GetTxtRecordsAsync(string zoneId, string recordName, CancellationToken cancellationToken)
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
        await SendJsonAsync(HttpMethod.Post, path, body, cancellationToken);
    }

    private async Task SendJsonAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {RequireToken()}");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        _ = await EnsureSuccessAsync(response, path, cancellationToken);
    }

    private static DnsRecord ParseDnsRecord(JsonElement item, string zoneId)
    {
        var recordId = item.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(recordId))
            throw new CloudflareDnsException("Cloudflare returned a DNS record without an id.");

        var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
        var type = item.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? string.Empty : string.Empty;
        var content = item.TryGetProperty("content", out var contentElement) ? contentElement.GetString() ?? string.Empty : string.Empty;
        var ttl = item.TryGetProperty("ttl", out var ttlElement) && ttlElement.TryGetInt32(out var parsedTtl) ? parsedTtl : 0;
        int? priority = item.TryGetProperty("priority", out var priorityElement) && priorityElement.TryGetInt32(out var parsedPriority)
            ? parsedPriority
            : null;
        bool? proxied = item.TryGetProperty("proxied", out var proxiedElement) && proxiedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? proxiedElement.GetBoolean()
            : null;

        return new DnsRecord(
            $"cf:{zoneId}:{recordId}",
            name,
            type,
            content,
            ttl,
            priority,
            proxied,
            IsSupportedType(type));
    }

    private static Dictionary<string, object> BuildRecordBody(DnsRecordInput record)
    {
        var body = new Dictionary<string, object>
        {
            ["name"] = record.Name.Trim(),
            ["type"] = record.Type.Trim().ToUpperInvariant(),
            ["content"] = record.Content,
            ["ttl"] = record.Ttl > 0 ? record.Ttl : AutomaticTtl,
        };

        var type = record.Type.Trim().ToUpperInvariant();
        if (type is "A" or "AAAA" or "CNAME")
            body["proxied"] = record.Proxied ?? false;
        if (type == "MX")
            body["priority"] = record.Priority ?? throw new ArgumentException("MX records require a priority.", nameof(record));

        return body;
    }

    private static bool IsSupportedType(string type) =>
        type.Equals("A", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("AAAA", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("CNAME", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("TXT", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("MX", StringComparison.OrdinalIgnoreCase);

    private static void ValidateRecord(DnsRecordInput record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Name);
        ArgumentNullException.ThrowIfNull(record.Content);
        if (!IsSupportedType(record.Type))
            throw new ArgumentException($"DNS record type '{record.Type}' is not supported by the editor.", nameof(record));
        if (record.Ttl < 0)
            throw new ArgumentOutOfRangeException(nameof(record), "TTL cannot be negative.");
        if (record.Type.Equals("MX", StringComparison.OrdinalIgnoreCase) &&
            (record.Priority is null || record.Priority < 0 || record.Priority > 65535))
            throw new ArgumentException("MX priority must be between 0 and 65535.", nameof(record));
    }

    private static string ParseScopedRecordId(string id, string zoneId)
    {
        var parts = id.Split(':', 3);
        if (parts.Length != 3 || parts[0] != "cf" || !string.Equals(parts[1], zoneId, StringComparison.Ordinal))
            throw new CloudflareDnsException("The DNS zone configuration changed after these records were loaded. Reload the DNS records before editing.");
        return parts[2];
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