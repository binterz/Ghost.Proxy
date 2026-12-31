using System.Security.Cryptography.X509Certificates;
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using Certes.Jws;
using Certes.Pkcs;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Issuance;

public sealed class CertesCertificateIssuer : ICertificateIssuer
{
    private const int Dns01AuthorizationRetryCount = 5;
    private readonly IEnumerable<IAcmeChallengeHandler> _challengeHandlers;
    private readonly Dns01PropagationChecker _dnsPropagationChecker;
    private readonly CertificateOptions _options;
    private readonly SettingsService _settings;
    private readonly ILogger<CertesCertificateIssuer> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private AccountKey? _accountKey;
    private IAccountContext? _account;
    private Uri? _accountDirectoryUri;

    public CertesCertificateIssuer(
        IEnumerable<IAcmeChallengeHandler> challengeHandlers,
        Dns01PropagationChecker dnsPropagationChecker,
        IOptions<CertificateOptions> options,
        SettingsService settings,
        ILogger<CertesCertificateIssuer> logger)
    {
        _challengeHandlers = challengeHandlers;
        _dnsPropagationChecker = dnsPropagationChecker;
        _options = options.Value;
        _settings = settings;
        _logger = logger;
    }

    public async Task<CertificateIssueResult> IssueAsync(string hostname, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostname);

        await _gate.WaitAsync(cancellationToken);
        var challengeInfos = new List<AcmeChallengeInfo>();
        try
        {
            var acmeSettings = await GetEffectiveAcmeSettingsAsync(cancellationToken);
            var directoryUri = GetDirectoryUri(acmeSettings);
            var acme = CreateAcmeContext(directoryUri, GetOrCreateAccountKey());
            await EnsureAccountAsync(acme, directoryUri, acmeSettings, cancellationToken);

            IOrderContext? order = null;
            var retriesUsed = 0;
            while (true)
            {
                order = await acme.NewOrder([hostname], null, null);
                var authorizations = await order.Authorizations();

                try
                {
                    foreach (var authorization in authorizations)
                        await ValidateAuthorizationAsync(authorization, hostname, challengeInfos, cancellationToken);

                    break;
                }
                catch (RetryableDns01AuthorizationException ex)
                {
                    if (retriesUsed >= Dns01AuthorizationRetryCount)
                    {
                        throw new InvalidOperationException(
                            $"DNS-01 authorization for '{hostname}' failed after {retriesUsed + 1} ACME attempts. Last ACME diagnostic: {ex.Message}",
                            ex);
                    }

                    var delay = TimeSpan.FromSeconds(1 << retriesUsed);
                    _logger.LogWarning(
                        ex,
                        "DNS-01 authorization for '{Hostname}' failed on attempt {Attempt}; retrying with a new ACME order in {Delay} (up to {MaxAttempts} attempts).",
                        hostname,
                        retriesUsed + 1,
                        delay,
                        Dns01AuthorizationRetryCount + 1);
                    retriesUsed++;
                    await Task.Delay(delay, cancellationToken);
                }
            }

            var completedOrder = order ?? throw new InvalidOperationException("ACME order was not created.");
            var certificateKey = KeyFactory.NewKey(KeyAlgorithm.ES256);
            var csrBuilder = await completedOrder.CreateCsr(certificateKey);
            csrBuilder.SubjectAlternativeNames = [hostname];

            await completedOrder.Finalize(csrBuilder.Generate());
            var chain = await WaitForOrderAsync(completedOrder, hostname, cancellationToken);

            var pfx = chain.ToPfx(certificateKey).Build(hostname, _options.Storage.PfxPassword);

            using var leaf = X509Certificate2.CreateFromPem(chain.Certificate.ToPem());
            var expiresAt = leaf.NotAfter;
            var serial = leaf.GetSerialNumberString();

            _logger.LogInformation("Issued certificate for {Hostname}, expires {ExpiresAt:o}.", hostname, expiresAt);

            return new CertificateIssueResult(pfx, expiresAt, serial);
        }
        finally
        {
            try
            {
                await CleanupChallengesAsync(challengeInfos);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private AcmeContext CreateAcmeContext(Uri directoryUri, AccountKey accountKey) =>
        new(directoryUri, accountKey.SignatureKey);

    private async Task<EffectiveAcmeSettings> GetEffectiveAcmeSettingsAsync(CancellationToken cancellationToken)
    {
        var overrides = await _settings.GetOverridesAsync(cancellationToken);
        return new EffectiveAcmeSettings(
            overrides?.AcmeServer ?? _options.Acme.Server,
            overrides?.AcmeDirectoryUrl ?? _options.Acme.DirectoryUrl,
            overrides?.AcmeContactEmail ?? _options.Acme.ContactEmail);
    }

    private Uri GetDirectoryUri(EffectiveAcmeSettings acmeSettings) => acmeSettings.Server switch
    {
        AcmeServer.LetsEncryptProduction => WellKnownServers.LetsEncryptV2,
        AcmeServer.LetsEncryptStaging => WellKnownServers.LetsEncryptStagingV2,
        AcmeServer.Custom => new Uri(
            acmeSettings.DirectoryUrl
            ?? throw new InvalidOperationException(
                $"An ACME directory URL is required when the server is '{AcmeServer.Custom}' " +
                $"(set {CertificateOptions.SectionName}:Acme:DirectoryUrl or the AcmeDirectoryUrl setting).")),
        _ => throw new ArgumentOutOfRangeException(nameof(CertificateOptions), acmeSettings.Server, "Unknown ACME server."),
    };

    private AccountKey GetOrCreateAccountKey()
    {
        if (_accountKey is not null)
            return _accountKey;

        var path = _options.Acme.AccountKeyPath;

        if (File.Exists(path))
        {
            using var read = File.OpenRead(path);
            _accountKey = new AccountKey(KeyInfo.From(read));
            return _accountKey;
        }

        _accountKey = new AccountKey(KeyAlgorithm.ES256);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            System.IO.Directory.CreateDirectory(directory);

        using var write = File.Create(path);
        KeyInfoExtensions.Save(_accountKey.Export(), write);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        _logger.LogInformation("Created new ACME account key at {Path}.", path);

        return _accountKey;
    }

    private async Task EnsureAccountAsync(
        IAcmeContext acme,
        Uri directoryUri,
        EffectiveAcmeSettings acmeSettings,
        CancellationToken cancellationToken)
    {
        if (_account is not null && _accountDirectoryUri == directoryUri)
            return;

        // ACME accounts are per-server, so a settings change that switched the directory
        // invalidates the cached account and a new one must be resolved/created.
        _account = null;

        try
        {
            var existing = await acme.Account();
            if (existing is not null)
            {
                _account = existing;
                _accountDirectoryUri = directoryUri;
                return;
            }
        }
        catch (AcmeException)
        {
            // No account exists yet (or it is not retrievable); fall through and create one.
        }

        var contact = string.IsNullOrWhiteSpace(acmeSettings.ContactEmail)
            ? new List<string>()
            : [$"mailto:{acmeSettings.ContactEmail}"];

        _account = await acme.NewAccount(contact, true);
        _accountDirectoryUri = directoryUri;
        _logger.LogInformation("Registered new ACME account.");
    }

    private async Task ValidateAuthorizationAsync(
        IAuthorizationContext authorization,
        string hostname,
        List<AcmeChallengeInfo> challengeInfos,
        CancellationToken cancellationToken)
    {
        var challenge = _options.Challenge.Type switch
        {
            CertificateChallengeType.Dns01 => await authorization.Dns(),
            CertificateChallengeType.Http01 => await authorization.Http(),
            _ => throw new ArgumentOutOfRangeException(nameof(CertificateOptions), _options.Challenge.Type, "Unknown challenge type."),
        };

        var handler = _challengeHandlers.FirstOrDefault(h => h.ChallengeType == _options.Challenge.Type)
            ?? throw new InvalidOperationException($"No challenge handler registered for '{_options.Challenge.Type}'.");

        var challengeInfo = new AcmeChallengeInfo(hostname, challenge.Token, challenge.KeyAuthz);
        challengeInfos.Add(challengeInfo);

        await handler.PrepareAsync(challengeInfo, cancellationToken);

        if (_options.Challenge.Type == CertificateChallengeType.Dns01)
        {
            await _dnsPropagationChecker.EnsureVisibleAsync(
                Dns01ChallengeHandler.RecordName(hostname),
                Dns01ChallengeHandler.ComputeTxtValue(challenge.KeyAuthz),
                cancellationToken);
        }

        await challenge.Validate();
        await WaitForAuthorizationAsync(authorization, challenge, hostname, cancellationToken);
    }

    private async Task CleanupChallengesAsync(IReadOnlyCollection<AcmeChallengeInfo> challengeInfos)
    {
        if (challengeInfos.Count == 0)
            return;

        var handler = _challengeHandlers.FirstOrDefault(h => h.ChallengeType == _options.Challenge.Type);
        if (handler is null)
        {
            _logger.LogWarning("No challenge handler is available to clean up {ChallengeType} records.", _options.Challenge.Type);
            return;
        }

        foreach (var challengeInfo in challengeInfos)
        {
            try
            {
                await handler.CleanupAsync(challengeInfo, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clean up the {ChallengeType} challenge for '{Hostname}'.", _options.Challenge.Type, challengeInfo.Hostname);
            }
        }
    }

    private async Task WaitForAuthorizationAsync(
        IAuthorizationContext authorization,
        IChallengeContext challenge,
        string hostname,
        CancellationToken cancellationToken)
    {
        if (authorization is not IResourceContext<Authorization> resource)
            throw new InvalidOperationException("Authorization context does not support status polling.");

        var deadline = DateTimeOffset.UtcNow.AddMinutes(_options.ValidationTimeoutMinutes);
        var pollInterval = TimeSpan.FromSeconds(Math.Max(1, _options.ValidationPollSeconds));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var current = await resource.Resource();
            switch (current.Status)
            {
                case AuthorizationStatus.Valid:
                    return;
                case AuthorizationStatus.Invalid:
                case AuthorizationStatus.Revoked:
                case AuthorizationStatus.Deactivated:
                case AuthorizationStatus.Expired:
                    var detail = await DescribeChallengeErrorAsync(challenge);
                    var message = $"Authorization for '{hostname}' reached terminal status '{current.Status}'{detail}";
                    if (IsRetryableDns01AuthorizationError(_options.Challenge.Type, current.Status, detail))
                    {
                        throw new RetryableDns01AuthorizationException(message);
                    }

                    throw new InvalidOperationException(message);
            }

            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException($"Validation of '{hostname}' did not complete within {_options.ValidationTimeoutMinutes} minute(s).");

            await Task.Delay(pollInterval, cancellationToken);
        }
    }

    // Certes' Authorization model drops the ACME error object, but the challenge resource
    // still carries the server's reason (e.g. DNSNXDOMAIN vs Incorrect TXT record).
    private static async Task<string> DescribeChallengeErrorAsync(IChallengeContext challenge)
    {
        try
        {
            if (challenge is not IResourceContext<Challenge> resource)
                return string.Empty;

            var error = (await resource.Resource()).Error;
            var detail = string.IsNullOrWhiteSpace(error?.Detail) ? error?.Type : error?.Detail;

            return string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort diagnostics must never mask the terminal-status failure.
            return string.Empty;
        }
    }

    internal static bool IsRetryableDns01AuthorizationError(
        CertificateChallengeType challengeType,
        AuthorizationStatus? status,
        string detail) =>
        challengeType == CertificateChallengeType.Dns01 &&
        status == AuthorizationStatus.Invalid &&
        (detail.Contains("DNS", StringComparison.OrdinalIgnoreCase) ||
         detail.Contains("TXT", StringComparison.OrdinalIgnoreCase) ||
         detail.Contains("NXDOMAIN", StringComparison.OrdinalIgnoreCase) ||
         detail.Contains("SERVFAIL", StringComparison.OrdinalIgnoreCase));

    private async Task<CertificateChain> WaitForOrderAsync(IOrderContext order, string hostname, CancellationToken cancellationToken)
    {
        if (order is not IResourceContext<Order> resource)
            throw new InvalidOperationException("Order context does not support status polling.");

        var deadline = DateTimeOffset.UtcNow.AddMinutes(_options.ValidationTimeoutMinutes);
        var pollInterval = TimeSpan.FromSeconds(Math.Max(1, _options.ValidationPollSeconds));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var current = await resource.Resource();
            switch (current.Status)
            {
                case OrderStatus.Valid:
                    return await order.Download();
                case OrderStatus.Invalid:
                    throw new InvalidOperationException($"Order for '{hostname}' became invalid.");
            }

            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException($"Order for '{hostname}' did not finalize within {_options.ValidationTimeoutMinutes} minute(s).");

            await Task.Delay(pollInterval, cancellationToken);
        }
    }

    private sealed record EffectiveAcmeSettings(AcmeServer Server, string? DirectoryUrl, string? ContactEmail);

    private sealed class RetryableDns01AuthorizationException(string message) : InvalidOperationException(message);
}