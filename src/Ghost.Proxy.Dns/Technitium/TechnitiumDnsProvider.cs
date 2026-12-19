using System.Globalization;
using System.Text;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Dns.Technitium;

public sealed class TechnitiumDnsProvider : IDnsProvider
{
    private const string TokenName = "Ghost.Proxy";

    private readonly HttpClient _httpClient;
    private readonly TechnitiumOptions _options;
    private readonly SettingsService _settings;
    private readonly ILogger<TechnitiumDnsProvider> _logger;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private string? _token;

    public TechnitiumDnsProvider(
        HttpClient httpClient,
        IOptions<TechnitiumOptions> options,
        SettingsService settings,
        ILogger<TechnitiumDnsProvider> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _settings = settings;
        _logger = logger;
    }

    public async Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);
        var (zone, ttlSeconds) = await GetChallengeParametersAsync(cancellationToken);

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("domain", recordName),
            new("type", "TXT"),
            new("overwrite", "true"),
        };

        AddOptional(parameters, "zone", zone);

        if (ttlSeconds > 0)
            parameters.Add(new("ttl", ttlSeconds.ToString(CultureInfo.InvariantCulture)));

        if (values.Count == 1)
            parameters.Add(new("text", values[0]));
        else
            parameters.Add(new("characterStringsBase64", string.Join(',', values.Select(value => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))))));

        await PostAsync("zones/records/add", parameters, cancellationToken);
    }

    public async Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        Validate(recordName, values);
        var (zone, _) = await GetChallengeParametersAsync(cancellationToken);

        foreach (var value in values)
        {
            var parameters = new List<KeyValuePair<string, string>>
            {
                new("domain", recordName),
                new("type", "TXT"),
                new("text", value),
            };

            AddOptional(parameters, "zone", zone);

            await PostAsync("zones/records/delete", parameters, cancellationToken);
        }
    }

    private async Task<(string? Zone, int TtlSeconds)> GetChallengeParametersAsync(CancellationToken cancellationToken)
    {
        var overrides = await _settings.GetOverridesAsync(cancellationToken);
        return (overrides?.Dns01Zone ?? _options.Zone, overrides?.Dns01TtlSeconds ?? _options.TtlSeconds);
    }

    private async Task PostAsync(string path, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(cancellationToken);

        var query = string.Join('&', parameters.Select(parameter =>
            $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{path}?{query}")
        {
            Content = new StringContent(string.Empty),
        };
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
    }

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
                    $"{TechnitiumOptions.SectionName}:Token (or User and Password) must be configured.");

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