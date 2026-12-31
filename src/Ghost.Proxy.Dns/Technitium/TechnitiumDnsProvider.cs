using System.Globalization;
using System.Text;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Dns.Technitium;

public sealed class TechnitiumDnsProvider : IDnsProvider, IDnsRecordManager
{
    private const string TokenName = "Ghost.Proxy";

    private readonly HttpClient _httpClient;
    private readonly TechnitiumOptions _options;
    private readonly ILogger<TechnitiumDnsProvider> _logger;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private string? _token;

    public TechnitiumDnsProvider(
        HttpClient httpClient,
        TechnitiumOptions options,
        ILogger<TechnitiumDnsProvider> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    public async Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("domain", recordName),
            new("type", "TXT"),
            new("overwrite", "true"),
        };

        AddOptional(parameters, "zone", _options.Zone);

        if (_options.TtlSeconds > 0)
            parameters.Add(new("ttl", _options.TtlSeconds.ToString(CultureInfo.InvariantCulture)));

        if (values.Count == 1)
            parameters.Add(new("text", values[0]));
        else
            parameters.Add(new("characterStringsBase64", string.Join(',', values.Select(value => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))))));

        await PostAsync("zones/records/add", parameters, cancellationToken);
    }

    public async Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);

        foreach (var value in values)
        {
            var parameters = new List<KeyValuePair<string, string>>
            {
                new("domain", recordName),
                new("type", "TXT"),
                new("text", value),
            };

            AddOptional(parameters, "zone", _options.Zone);

            await PostAsync("zones/records/delete", parameters, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<DnsRecord>> ListRecordsAsync(CancellationToken cancellationToken = default)
    {
        var zone = RequireManagementZone();
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("domain", zone),
            new("zone", zone),
            new("listZone", "true"),
        };
        var root = await SendApiAsync(HttpMethod.Get, "zones/records/get", parameters, cancellationToken);
        var records = FindRecords(root);
        return records.EnumerateArray().Select(record => ParseRecord(record, zone)).ToArray();
    }

    public async Task CreateRecordAsync(DnsRecordInput record, CancellationToken cancellationToken = default)
    {
        ValidateRecord(record);
        var zone = RequireManagementZone();
        var parameters = CommonRecordParameters(record, zone);
        AddRecordValue(parameters, record.Type, record.Content, record.Priority);
        parameters.Add(new("overwrite", "false"));
        await PostAsync("zones/records/add", parameters, cancellationToken);
    }

    public async Task UpdateRecordAsync(string id, DnsRecordInput record, CancellationToken cancellationToken = default)
    {
        ValidateRecord(record);
        var zone = RequireManagementZone();
        var identity = ParseRecordId(id, zone);
        var current = await ListRecordsAsync(cancellationToken);
        if (!current.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new TechnitiumDnsException("The selected DNS record is no longer present in this zone. Reload the DNS records before editing.");
        if (!string.Equals(identity.Type, record.Type, StringComparison.OrdinalIgnoreCase))
            throw new TechnitiumDnsException("The selected DNS record type cannot be changed in the editor.");
        if (!string.Equals(identity.Name, record.Name, StringComparison.OrdinalIgnoreCase))
            throw new TechnitiumDnsException("The selected DNS record name cannot be changed in the editor.");

        var parameters = CommonRecordParameters(record, zone);
        AddUpdateRecordValue(parameters, identity, record);
        await PostAsync("zones/records/update", parameters, cancellationToken);
    }

    public async Task DeleteRecordAsync(string id, CancellationToken cancellationToken = default)
    {
        var zone = RequireManagementZone();
        var identity = ParseRecordId(id, zone);
        if (!IsSupportedType(identity.Type))
            throw new TechnitiumDnsException("The selected DNS record is read-only and cannot be deleted from this editor.");
        var current = await ListRecordsAsync(cancellationToken);
        if (!current.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new TechnitiumDnsException("The selected DNS record is no longer present in this zone. Reload the DNS records before deleting.");

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("domain", identity.Name),
            new("zone", zone),
            new("type", identity.Type),
        };
        AddRecordValue(parameters, identity.Type, identity.Content, identity.Priority);
        await PostAsync("zones/records/delete", parameters, cancellationToken);
    }

    private async Task PostAsync(string path, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        _ = await SendApiAsync(HttpMethod.Post, path, parameters, cancellationToken);
    }

    private async Task<JsonElement> SendApiAsync(
        HttpMethod method,
        string path,
        IReadOnlyList<KeyValuePair<string, string>> parameters,
        CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(cancellationToken);

        var query = string.Join('&', parameters.Select(parameter =>
            $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));

        using var request = new HttpRequestMessage(method, $"{path}?{query}");
        if (method == HttpMethod.Post)
            request.Content = new StringContent(string.Empty);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new TechnitiumDnsException($"Technitium API call '{path}' failed with HTTP {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.TryGetProperty("status", out var status) &&
            status.GetString() == "error")
        {
            var message = root.TryGetProperty("errorMessage", out var errorMessage)
                ? errorMessage.GetString()
                : body;
            throw new TechnitiumDnsException($"Technitium API call '{path}' failed: {message}");
        }

        return root.Clone();
    }

    private static List<KeyValuePair<string, string>> CommonRecordParameters(DnsRecordInput record, string zone)
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("domain", record.Name.Trim()),
            new("type", record.Type.Trim().ToUpperInvariant()),
            new("zone", zone),
        };
        if (record.Ttl > 0)
            parameters.Add(new("ttl", record.Ttl.ToString(CultureInfo.InvariantCulture)));
        return parameters;
    }

    private static void AddRecordValue(List<KeyValuePair<string, string>> parameters, string type, string content, int? priority)
    {
        switch (type.ToUpperInvariant())
        {
            case "A":
            case "AAAA":
                parameters.Add(new("ipAddress", content));
                break;
            case "CNAME":
                parameters.Add(new("cname", content));
                break;
            case "TXT":
                parameters.Add(new("text", content));
                break;
            case "MX":
                parameters.Add(new("exchange", content));
                parameters.Add(new("preference", (priority ?? 0).ToString(CultureInfo.InvariantCulture)));
                break;
        }
    }

    private static void AddUpdateRecordValue(
        List<KeyValuePair<string, string>> parameters,
        TechnitiumRecordIdentity existing,
        DnsRecordInput updated)
    {
        if (existing.Type.Equals("MX", StringComparison.OrdinalIgnoreCase))
        {
            AddRecordValue(parameters, existing.Type, existing.Content, existing.Priority);
            parameters.Add(new("newExchange", updated.Content));
            parameters.Add(new("newPreference", (updated.Priority ?? 0).ToString(CultureInfo.InvariantCulture)));
            return;
        }

        AddRecordValue(parameters, existing.Type, existing.Content, existing.Priority);
        var newValueParameter = existing.Type.ToUpperInvariant() switch
        {
            "A" or "AAAA" => "newIpAddress",
            "CNAME" => "newCname",
            "TXT" => "newText",
            _ => throw new TechnitiumDnsException($"DNS record type '{existing.Type}' is not supported by the editor."),
        };
        parameters.Add(new(newValueParameter, updated.Content));
    }

    private static JsonElement FindRecords(JsonElement root)
    {
        if (root.TryGetProperty("records", out var records) && records.ValueKind == JsonValueKind.Array)
            return records;
        if (root.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object)
            return FindRecords(response);
        throw new TechnitiumDnsException("Technitium records response did not contain a records array.");
    }

    private DnsRecord ParseRecord(JsonElement record, string zone)
    {
        var name = GetString(record, "name") ?? string.Empty;
        var type = GetString(record, "type") ?? string.Empty;
        var ttl = record.TryGetProperty("ttl", out var ttlElement) && ttlElement.TryGetInt32(out var parsedTtl) ? parsedTtl : 0;
        var rData = record.TryGetProperty("rData", out var data) && data.ValueKind == JsonValueKind.Object ? data : default;
        var priority = GetInt(rData, "preference") ?? GetInt(rData, "priority");
        var content = type.ToUpperInvariant() switch
        {
            "A" or "AAAA" => GetString(rData, "ipAddress"),
            "CNAME" => GetString(rData, "cname"),
            "TXT" => GetText(rData, "text"),
            "MX" => GetString(rData, "exchange"),
            _ => rData.ValueKind == JsonValueKind.Undefined ? string.Empty : rData.GetRawText(),
        } ?? string.Empty;
        var identity = new TechnitiumRecordIdentity(_options.ServerUrl?.TrimEnd('/'), zone, name, type, content, priority);
        return new DnsRecord(EncodeRecordId(identity), name, type, content, ttl, priority, null, IsSupportedType(type));
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static string? GetText(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        if (value.ValueKind == JsonValueKind.Array)
            return string.Concat(value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()));
        return null;
    }

    private static string EncodeRecordId(TechnitiumRecordIdentity identity)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(identity);
        return $"tn:{Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

    private TechnitiumRecordIdentity ParseRecordId(string id, string zone)
    {
        try
        {
            if (!id.StartsWith("tn:", StringComparison.Ordinal))
                throw new FormatException();
            var encoded = id[3..].Replace('-', '+').Replace('_', '/');
            encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
            var identity = JsonSerializer.Deserialize<TechnitiumRecordIdentity>(Convert.FromBase64String(encoded));
            if (identity is null ||
                !string.Equals(identity.Zone, zone, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(identity.ServerUrl, _options.ServerUrl?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
            return identity;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new TechnitiumDnsException("The DNS zone configuration changed after these records were loaded. Reload the DNS records before editing.");
        }
    }

    private string RequireManagementZone()
    {
        if (string.IsNullOrWhiteSpace(_options.Zone))
            throw new TechnitiumDnsException("A Technitium zone must be configured in Settings → DNS before managing records.");
        return _options.Zone.Trim();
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
        if (record.Type.Equals("MX", StringComparison.OrdinalIgnoreCase) && (record.Priority is null || record.Priority < 0 || record.Priority > 65535))
            throw new ArgumentException("MX priority must be between 0 and 65535.", nameof(record));
    }

    private sealed record TechnitiumRecordIdentity(string? ServerUrl, string Zone, string Name, string Type, string Content, int? Priority);

    private async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_options.Token))
            return _options.Token;

        if (_token is not null)
            return _token;

        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null)
                return _token;

            if (string.IsNullOrWhiteSpace(_options.User) || string.IsNullOrWhiteSpace(_options.Password))
                throw new TechnitiumDnsException(
                    "Technitium: an API token (or user and password) must be configured — set them in Settings → DNS.");

            var parameters = new List<KeyValuePair<string, string>>
            {
                new("user", _options.User),
                new("pass", _options.Password),
                new("tokenName", TokenName),
            };

            var query = string.Join('&', parameters.Select(parameter =>
                $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));

            using var request = new HttpRequestMessage(HttpMethod.Post, $"user/createToken?{query}")
            {
                Content = new StringContent(string.Empty),
            };

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
                throw new TechnitiumDnsException($"Technitium token creation failed with HTTP {(int)response.StatusCode}: {body}");

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.TryGetProperty("status", out var status) && status.GetString() == "error")
            {
                var message = root.TryGetProperty("errorMessage", out var errorMessage)
                    ? errorMessage.GetString()
                    : body;
                throw new TechnitiumDnsException($"Technitium token creation failed: {message}");
            }

            if (!root.TryGetProperty("token", out var token) || token.ValueKind != JsonValueKind.String)
                throw new TechnitiumDnsException("Technitium token creation response did not contain a token.");

            _token = token.GetString()
                ?? throw new TechnitiumDnsException("Technitium token creation response contained an empty token.");

            _logger.LogInformation("Created Technitium API token '{TokenName}'.", TokenName);

            return _token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static void Validate(string recordName, IReadOnlyList<string> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordName);

        if (values.Count == 0)
            throw new ArgumentException("At least one TXT value is required.", nameof(values));
    }

    private static void AddOptional(List<KeyValuePair<string, string>> parameters, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            parameters.Add(new(key, value));
    }
}