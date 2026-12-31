using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using System.Text;
using AuthorizationStatus = Certes.Acme.Resource.AuthorizationStatus;
using Ghost.Proxy.Certificates;
using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Certificates.Storage;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Observability;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Tests;

public class Dns01ChallengeHandlerTests
{
    private const string KeyAuthorization = "test.key.authorization.value";
    private const string ExpectedTxtValue = "3HhobzkoWDcR21G2K0SCYO7TmE7aKp6zkMKy_En34hc";

    [Fact]
    public async Task Prepare_SetsAcmeChallengeTxtRecord()
    {
        var dns = new FakeDnsProvider();
        var handler = new Dns01ChallengeHandler(dns, NullLogger<Dns01ChallengeHandler>.Instance);

        await handler.PrepareAsync(new AcmeChallengeInfo("example.com", "token", KeyAuthorization));

        var call = Assert.Single(dns.SetCalls);
        Assert.Equal("_acme-challenge.example.com", call.RecordName);
        Assert.Equal([ExpectedTxtValue], call.Values);
    }

    [Fact]
    public async Task Cleanup_DeletesTheTxtRecordItSet()
    {
        var dns = new FakeDnsProvider();
        var handler = new Dns01ChallengeHandler(dns, NullLogger<Dns01ChallengeHandler>.Instance);

        await handler.CleanupAsync(new AcmeChallengeInfo("example.com", "token", KeyAuthorization));

        var call = Assert.Single(dns.DeleteCalls);
        Assert.Equal("_acme-challenge.example.com", call.RecordName);
        Assert.Equal([ExpectedTxtValue], call.Values);
    }

    [Fact]
    public async Task Prepare_RetainsEarlierChallengeValuesForTheSameHostname()
    {
        var dns = new FakeDnsProvider();
        var handler = new Dns01ChallengeHandler(dns, NullLogger<Dns01ChallengeHandler>.Instance);
        const string secondKeyAuthorization = "second.challenge.key.authorization";

        await handler.PrepareAsync(new AcmeChallengeInfo("example.com", "token-1", KeyAuthorization));
        await handler.PrepareAsync(new AcmeChallengeInfo("example.com", "token-2", secondKeyAuthorization));

        Assert.Equal(2, dns.SetCalls[1].Values.Count);
        Assert.Contains(ExpectedTxtValue, dns.SetCalls[1].Values);
        Assert.Empty(dns.DeleteCalls);

        await handler.CleanupAsync(new AcmeChallengeInfo("example.com", "token-1", KeyAuthorization));
        await handler.CleanupAsync(new AcmeChallengeInfo("example.com", "token-2", secondKeyAuthorization));

        Assert.Equal(2, dns.DeleteCalls.Count);
    }

    [Fact]
    public void ChallengeType_IsDns01()
    {
        Assert.Equal(
            CertificateChallengeType.Dns01,
            new Dns01ChallengeHandler(new FakeDnsProvider(), NullLogger<Dns01ChallengeHandler>.Instance).ChallengeType);
    }
}

public class Dns01AuthorizationRetryTests
{
    [Theory]
    [InlineData(CertificateChallengeType.Dns01, AuthorizationStatus.Invalid, "DNS problem: NXDOMAIN", true)]
    [InlineData(CertificateChallengeType.Dns01, AuthorizationStatus.Invalid, "Incorrect TXT record", true)]
    [InlineData(CertificateChallengeType.Dns01, AuthorizationStatus.Invalid, "rate limit exceeded", false)]
    [InlineData(CertificateChallengeType.Dns01, AuthorizationStatus.Revoked, "DNS problem: NXDOMAIN", false)]
    [InlineData(CertificateChallengeType.Http01, AuthorizationStatus.Invalid, "DNS problem: NXDOMAIN", false)]
    public void IsRetryableDns01AuthorizationError_OnlyRetriesDnsRelatedInvalidDnsAuthorizations(
        CertificateChallengeType challengeType,
        AuthorizationStatus status,
        string detail,
        bool expected)
    {
        Assert.Equal(expected, CertesCertificateIssuer.IsRetryableDns01AuthorizationError(challengeType, status, detail));
    }
}

public class Dns01PropagationCheckerTests
{
    [Fact]
    public async Task EnsureVisibleAsync_UsesExponentialBackoffUntilRecordAppears()
    {
        var resolver = new SequenceTxtRecordResolver(false, false, true);
        var delays = new List<TimeSpan>();
        var checker = CreateChecker(resolver, delays);

        await checker.EnsureVisibleAsync("_acme-challenge.example.com", "expected-value");

        Assert.Equal(3, resolver.LookupCount);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task EnsureVisibleAsync_WhenRecordNeverAppears_UsesSixChecksAndReportsPublicDns()
    {
        var resolver = new SequenceTxtRecordResolver(false);
        var delays = new List<TimeSpan>();
        var checker = CreateChecker(resolver, delays);

        var exception = await Assert.ThrowsAsync<DnsTxtPropagationException>(
            () => checker.EnsureVisibleAsync("_acme-challenge.example.com", "expected-value"));

        Assert.Equal(6, resolver.LookupCount);
        Assert.Equal(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16)],
            delays);
        Assert.Contains("_acme-challenge.example.com", exception.Message);
        Assert.Contains("public DNS", exception.Message);
    }

    [Fact]
    public async Task EnsureVisibleAsync_WhenCanceledDuringBackoff_ThrowsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var checker = new Dns01PropagationChecker(
            new SequenceTxtRecordResolver(false),
            NullLogger<Dns01PropagationChecker>.Instance,
            (_, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => checker.EnsureVisibleAsync("_acme-challenge.example.com", "expected-value", cancellation.Token));
    }

    private static Dns01PropagationChecker CreateChecker(SequenceTxtRecordResolver resolver, List<TimeSpan> delays) =>
        new(resolver, NullLogger<Dns01PropagationChecker>.Instance, (delay, _) =>
        {
            delays.Add(delay);
            return Task.CompletedTask;
        });

    private sealed class SequenceTxtRecordResolver(params bool[] answers) : IDnsTxtRecordResolver
    {
        public int LookupCount { get; private set; }

        public Task<bool> ContainsTxtRecordAsync(string recordName, string value, CancellationToken cancellationToken = default)
        {
            LookupCount++;
            return Task.FromResult(answers[Math.Min(LookupCount - 1, answers.Length - 1)]);
        }
    }
}

public class CloudflareDnsTxtRecordResolverTests
{
    [Fact]
    public async Task ContainsTxtRecordAsync_ParsesDnsOverHttpsTxtAnswer()
    {
        Uri? requestedUri = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Answer":[{"type":16,"data":"\"expected-value\""}]}""", Encoding.UTF8, "application/dns-json"),
            });
        }));
        var resolver = new CloudflareDnsTxtRecordResolver(httpClient);

        var found = await resolver.ContainsTxtRecordAsync("_acme-challenge.example.com", "expected-value");

        Assert.True(found);
        Assert.Contains("type=TXT", requestedUri!.Query);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            sendAsync(request, cancellationToken);
    }
}

public class Http01ChallengeHandlerTests
{
    [Fact]
    public async Task Prepare_StoresKeyAuthorizationUnderToken()
    {
        var store = new InMemoryHttp01ChallengeStore();
        var handler = new Http01ChallengeHandler(store);

        await handler.PrepareAsync(new AcmeChallengeInfo("example.com", "token-1", "key-auth-1"));

        Assert.Equal("key-auth-1", store.TryGet("token-1"));
    }

    [Fact]
    public async Task Cleanup_RemovesTheToken()
    {
        var store = new InMemoryHttp01ChallengeStore();
        var handler = new Http01ChallengeHandler(store);

        await handler.PrepareAsync(new AcmeChallengeInfo("example.com", "token-1", "key-auth-1"));
        await handler.CleanupAsync(new AcmeChallengeInfo("example.com", "token-1", "key-auth-1"));

        Assert.Null(store.TryGet("token-1"));
    }

    [Fact]
    public void ChallengeType_IsHttp01()
    {
        Assert.Equal(CertificateChallengeType.Http01, new Http01ChallengeHandler(new InMemoryHttp01ChallengeStore()).ChallengeType);
    }

    [Fact]
    public void Store_TryGet_UnknownTokenReturnsNull()
    {
        Assert.Null(new InMemoryHttp01ChallengeStore().TryGet("missing"));
    }
}

public class HostnameValidatorTests
{
    [Theory]
    [InlineData("example.com")]
    [InlineData("sub.example.com")]
    [InlineData("EXAMPLE.COM")]
    [InlineData("host-1.example.com")]
    [InlineData("localhost")]
    public void IsValid_AcceptsValidHostnames(string hostname)
    {
        Assert.True(HostnameValidator.IsValid(hostname));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-bad.example.com")]
    [InlineData("bad-.example.com")]
    [InlineData("exa mple.com")]
    [InlineData("https://example.com")]
    [InlineData("ex..com")]
    [InlineData("ex@ample.com")]
    public void IsValid_RejectsInvalidHostnames(string hostname)
    {
        Assert.False(HostnameValidator.IsValid(hostname));
    }

    [Fact]
    public void IsValid_RejectsOverlongLabelsAndNames()
    {
        Assert.False(HostnameValidator.IsValid($"{new string('a', 64)}.com"));
        Assert.False(HostnameValidator.IsValid(string.Join('.', Enumerable.Repeat(new string('a', 60), 5))));
    }

    [Fact]
    public void Normalize_TrimsLowercasesAndStripsTrailingDot()
    {
        Assert.Equal("example.com", HostnameValidator.Normalize("  EXAMPLE.com.  "));
    }
}

public class FileCertificateStoreTests : IDisposable
{
    private readonly string _directory;

    public FileCertificateStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"ghost-proxy-store-tests-{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripsCertificate()
    {
        var store = CreateStore("pfx-password");
        using var certificate = TestCertificates.CreateSelfSigned("example.com");
        var pfx = certificate.Export(X509ContentType.Pfx, "pfx-password");

        await store.SaveAsync("example.com", pfx);

        Assert.True(File.Exists(Path.Combine(_directory, "example.com.pfx")));

        using var loaded = await store.LoadAsync("example.com");
        Assert.NotNull(loaded);
        Assert.Equal(certificate.SerialNumber, loaded!.SerialNumber);
    }

    [Fact]
    public async Task LoadAsync_WhenMissing_ReturnsNull()
    {
        var store = CreateStore("");
        Assert.Null(await store.LoadAsync("missing.example.com"));
    }

    [Fact]
    public async Task LoadAll_ReturnsAllCertificatesKeyedByHostname()
    {
        var store = CreateStore("");
        using var first = TestCertificates.CreateSelfSigned("first.example.com");
        using var second = TestCertificates.CreateSelfSigned("second.example.com");

        await store.SaveAsync("first.example.com", first.Export(X509ContentType.Pfx, ""));
        await store.SaveAsync("second.example.com", second.Export(X509ContentType.Pfx, ""));

        var all = await store.LoadAllAsync();

        Assert.Equal(2, all.Count);
        Assert.True(all.ContainsKey("first.example.com"));
        Assert.True(all.ContainsKey("second.example.com"));
    }

    [Fact]
    public async Task LoadAll_WhenDirectoryMissing_ReturnsEmpty()
    {
        var store = CreateStore("");
        Assert.Empty(await store.LoadAllAsync());
    }

    [Fact]
    public async Task Delete_RemovesTheFile()
    {
        var store = CreateStore("");
        using var certificate = TestCertificates.CreateSelfSigned("example.com");
        await store.SaveAsync("example.com", certificate.Export(X509ContentType.Pfx, ""));

        await store.DeleteAsync("example.com");

        Assert.False(File.Exists(Path.Combine(_directory, "example.com.pfx")));
    }

    [Fact]
    public async Task Save_WithInvalidHostname_Throws()
    {
        var store = CreateStore("");
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync("bad host", [1, 2, 3]));
    }

    private FileCertificateStore CreateStore(string password) =>
        new(Options.Create(new CertificateOptions
        {
            Storage = { CertificateDirectory = _directory, PfxPassword = password },
        }), NullLogger<FileCertificateStore>.Instance);
}

public class SniCertificateSelectorTests
{
    [Fact]
    public async Task Select_AfterRefresh_ReturnsCertificateCaseInsensitively()
    {
        var store = new FakeCertificateStore();
        var selector = new Ghost.Proxy.Certificates.Hosting.SniCertificateSelector(
            store, NullLogger<Ghost.Proxy.Certificates.Hosting.SniCertificateSelector>.Instance);

        Assert.Null(selector.Select("example.com"));

        using var certificate = TestCertificates.CreateSelfSigned("example.com");
        store.Certificates["example.com"] = certificate;

        await selector.RefreshAsync(CancellationToken.None);

        var selected = selector.Select("EXAMPLE.com");
        Assert.NotNull(selected);
        Assert.Equal(certificate.SerialNumber, selected!.SerialNumber);
    }

    [Fact]
    public void Select_UnknownOrEmptyHostname_ReturnsNull()
    {
        var selector = new Ghost.Proxy.Certificates.Hosting.SniCertificateSelector(
            new FakeCertificateStore(), NullLogger<Ghost.Proxy.Certificates.Hosting.SniCertificateSelector>.Instance);

        Assert.Null(selector.Select(null));
        Assert.Null(selector.Select(""));
        Assert.Null(selector.Select("unknown.example.com"));
    }
}

public class CertificateServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;
    private readonly FakeCertificateStore _store = new();
    private readonly CertificateOptions _options = new();
    private readonly CertificateHistoryService _history;

    public CertificateServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"ghost-proxy-service-tests-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        _history = new CertificateHistoryService(_factory, NullLogger<CertificateHistoryService>.Instance);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        foreach (var path in new[] { _dbPath, $"{_dbPath}-shm", $"{_dbPath}-wal" })
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public async Task Request_NormalizesHostnameAndCreatesPending()
    {
        var service = CreateService();

        var certificate = await service.RequestAsync("  Example.COM.  ");

        Assert.Equal("example.com", certificate.Hostname);
        Assert.Equal(CertificateStatus.Pending, certificate.Status);
    }

    [Fact]
    public async Task Request_InvalidHostname_Throws()
    {
        var service = CreateService();

        await Assert.ThrowsAsync<ArgumentException>(() => service.RequestAsync("not a hostname"));
    }

    [Fact]
    public async Task Request_ExistingPending_ReturnsSameCertificate()
    {
        var service = CreateService();

        var first = await service.RequestAsync("example.com");
        var second = await service.RequestAsync("example.com");

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public async Task Request_ExistingIssued_ResetsToPending()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkIssuedAsync(certificate.Id, DateTime.UtcNow.AddDays(90), "SERIAL");

        var reissued = await service.RequestAsync("example.com");

        Assert.Equal(certificate.Id, reissued.Id);
        Assert.Equal(CertificateStatus.Pending, reissued.Status);
    }

    [Fact]
    public async Task GetDue_ReturnsExpectedCertificates()
    {
        var service = CreateService();
        _options.RenewalThresholdDays = 30;

        var pending = await service.RequestAsync("pending.example.com");

        var fresh = await service.RequestAsync("fresh.example.com");
        await service.MarkIssuedAsync(fresh.Id, DateTime.UtcNow.AddDays(60), "FRESH");

        var expiring = await service.RequestAsync("expiring.example.com");
        await service.MarkIssuedAsync(expiring.Id, DateTime.UtcNow.AddDays(10), "EXPIRING");

        var failed = await service.RequestAsync("failed.example.com");
        await service.MarkFailedAsync(failed.Id, "boom");

        var due = await service.GetDueAsync();

        Assert.Contains(due, c => c.Id == pending.Id);
        Assert.Contains(due, c => c.Id == expiring.Id);
        Assert.DoesNotContain(due, c => c.Id == fresh.Id);
        Assert.DoesNotContain(due, c => c.Id == failed.Id);
    }

    [Fact]
    public async Task GetDue_WhenSettingsOverrideThreshold_AppliesOverride()
    {
        var service = CreateService();
        _options.RenewalThresholdDays = 30;

        var expiring = await service.RequestAsync("expiring.example.com");
        await service.MarkIssuedAsync(expiring.Id, DateTime.UtcNow.AddDays(10), "EXPIRING");

        Assert.Contains(await service.GetDueAsync(), c => c.Id == expiring.Id);

        await new SettingsService(_factory, NullLogger<SettingsService>.Instance)
            .SaveAsync(new AppSettings { RenewalThresholdDays = 1 });

        Assert.DoesNotContain(await service.GetDueAsync(), c => c.Id == expiring.Id);
    }

    [Fact]
    public async Task TryMarkRenewing_ClaimsOnce()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        Assert.True(await service.TryMarkRenewingAsync(certificate.Id));
        Assert.False(await service.TryMarkRenewingAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Renewing, updated!.Status);
    }

    [Fact]
    public async Task ForceRetry_Failed_ResetsToPendingAndClearsError()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkFailedAsync(certificate.Id, "boom");

        Assert.True(await service.ForceRetryAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Pending, updated!.Status);
        Assert.Null(updated.LastError);
    }

    [Fact]
    public async Task ForceRetry_Issued_ResetsToPending()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkIssuedAsync(certificate.Id, DateTime.UtcNow.AddDays(90), "SERIAL");

        Assert.True(await service.ForceRetryAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Pending, updated!.Status);
    }

    [Fact]
    public async Task ForceRetry_FreshRenewing_IsRefused()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        Assert.True(await service.TryMarkRenewingAsync(certificate.Id));

        Assert.False(await service.ForceRetryAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Renewing, updated!.Status);
    }

    [Fact]
    public async Task ForceRetry_StaleRenewing_ResetsToPending()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        Assert.True(await service.TryMarkRenewingAsync(certificate.Id));
        AgeUpdatedAt(certificate.Id, TimeSpan.FromMinutes(30));

        Assert.True(await service.ForceRetryAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Pending, updated!.Status);
    }

    [Fact]
    public async Task ForceRetry_Pending_IsRefused()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        Assert.False(await service.ForceRetryAsync(certificate.Id));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Pending, updated!.Status);
    }

    [Fact]
    public async Task ForceRetry_UnknownId_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(await service.ForceRetryAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task MarkIssued_SetsFieldsAndClearsError()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkFailedAsync(certificate.Id, "previous error");

        var expiresAt = DateTime.UtcNow.AddDays(90);
        await service.MarkIssuedAsync(certificate.Id, expiresAt, "SERIAL-1");

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Issued, updated!.Status);
        Assert.Equal(expiresAt, updated.ExpiresAt);
        Assert.Equal("SERIAL-1", updated.SerialNumber);
        Assert.Null(updated.LastError);
        Assert.NotNull(updated.IssuedAt);
    }

    [Fact]
    public async Task MarkFailed_TruncatesLongErrors()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        await service.MarkFailedAsync(certificate.Id, new string('x', 5000));

        var updated = await service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Failed, updated!.Status);
        Assert.Equal(4000, updated.LastError!.Length);
    }

    [Fact]
    public async Task Delete_RemovesRowAndCertificateFile()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        Assert.True(await service.DeleteAsync(certificate.Id));
        Assert.Contains("example.com", _store.Deleted);
        Assert.Null(await service.GetAsync(certificate.Id));
        Assert.False(await service.DeleteAsync(certificate.Id));
    }

    [Fact]
    public async Task Request_RecordsRequestedEvent()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        var events = await _history.GetForCertificateAsync(certificate.Id);

        var requested = Assert.Single(events, e => e.EventType == CertificateEventType.Requested);
        Assert.Equal(certificate.Id, requested.CertificateId);
        Assert.Equal("example.com", requested.Hostname);
    }

    [Fact]
    public async Task Request_ReRequest_RecordsSecondRequestedEvent()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkFailedAsync(certificate.Id, "boom");

        var reRequested = await service.RequestAsync("example.com");

        Assert.Equal(certificate.Id, reRequested.Id);
        var events = await _history.GetForCertificateAsync(certificate.Id);
        var requestedEvents = events.Where(e => e.EventType == CertificateEventType.Requested).ToList();
        Assert.Equal(2, requestedEvents.Count);
        Assert.Contains(requestedEvents, e => e.Message?.Contains("previously") == true);
    }

    [Fact]
    public async Task ForceRetry_RecordsRetryForcedEvent()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");
        await service.MarkFailedAsync(certificate.Id, "boom");

        Assert.True(await service.ForceRetryAsync(certificate.Id));

        var events = await _history.GetForCertificateAsync(certificate.Id);
        Assert.Contains(events, e => e.EventType == CertificateEventType.RetryForced);
    }

    [Fact]
    public async Task Delete_RecordsDeletedEventAndKeepsHistory()
    {
        var service = CreateService();
        var certificate = await service.RequestAsync("example.com");

        Assert.True(await service.DeleteAsync(certificate.Id));

        Assert.Null(await service.GetAsync(certificate.Id));
        var events = await _history.GetForCertificateAsync(certificate.Id);
        Assert.Contains(events, e => e.EventType == CertificateEventType.Requested);
        Assert.Contains(events, e => e.EventType == CertificateEventType.Deleted);
    }

    private void AgeUpdatedAt(Guid id, TimeSpan age)
    {
        using var db = _factory.CreateDbContext();
        var certificate = db.ManagedCertificates.Single(c => c.Id == id);
        certificate.UpdatedAt = DateTime.UtcNow.Subtract(age);
        db.SaveChanges();
    }

    private CertificateService CreateService() =>
        new(_factory, _store, Options.Create(_options),
            new SettingsService(_factory, NullLogger<SettingsService>.Instance),
            _history,
            NullLogger<CertificateService>.Instance);
}

internal sealed class TestDbContextFactory(DbContextOptions<GhostProxyDbContext> options) : IDbContextFactory<GhostProxyDbContext>
{
    public GhostProxyDbContext CreateDbContext() => new(options);

    public Task<GhostProxyDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new GhostProxyDbContext(options));
}

public class CertificateWorkerTests
{
    [Fact]
    public async Task Reconcile_IssuesPendingCertificate()
    {
        await using var harness = await TestHarness.CreateAsync();
        var certificate = await harness.Service.RequestAsync("example.com");

        await harness.Worker.ReconcileAsync(CancellationToken.None);

        Assert.Equal(["example.com"], harness.Issuer.RequestedHostnames);
        Assert.True(harness.Store.Saved.ContainsKey("example.com"));

        var updated = await harness.Service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Issued, updated!.Status);
        Assert.Equal("ABC123", updated.SerialNumber);
    }

    [Fact]
    public async Task Reconcile_IssuanceFailure_MarksFailed()
    {
        await using var harness = await TestHarness.CreateAsync();
        var certificate = await harness.Service.RequestAsync("example.com");
        harness.Issuer.Responder = _ => throw new InvalidOperationException("dns exploded");

        await harness.Worker.ReconcileAsync(CancellationToken.None);

        var updated = await harness.Service.GetAsync(certificate.Id);
        Assert.Equal(CertificateStatus.Failed, updated!.Status);
        Assert.Contains("dns exploded", updated.LastError);
        Assert.Empty(harness.Store.Saved);
    }

    [Fact]
    public async Task Reconcile_RecordsProcessingAndIssuedEvents()
    {
        await using var harness = await TestHarness.CreateAsync();
        var certificate = await harness.Service.RequestAsync("example.com");

        await harness.Worker.ReconcileAsync(CancellationToken.None);

        var events = await harness.History.GetForCertificateAsync(certificate.Id);
        Assert.Contains(events, e => e.EventType == CertificateEventType.Requested);
        Assert.Contains(events, e => e.EventType == CertificateEventType.Processing);
        var issued = Assert.Single(events, e => e.EventType == CertificateEventType.Issued);
        Assert.Contains("ABC123", issued.Message);
    }

    [Fact]
    public async Task Reconcile_RecordsFailedEventWithError()
    {
        await using var harness = await TestHarness.CreateAsync();
        var certificate = await harness.Service.RequestAsync("example.com");
        harness.Issuer.Responder = _ => throw new InvalidOperationException("dns exploded");

        await harness.Worker.ReconcileAsync(CancellationToken.None);

        var events = await harness.History.GetForCertificateAsync(certificate.Id);
        Assert.Contains(events, e => e.EventType == CertificateEventType.Processing);
        var failed = Assert.Single(events, e => e.EventType == CertificateEventType.Failed);
        Assert.Contains("dns exploded", failed.Message);
    }

    [Fact]
    public async Task GetRecentAsync_ReturnsEventsNewestFirst()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.Service.RequestAsync("a.com");
        await harness.Service.RequestAsync("b.com");

        var recent = await harness.History.GetRecentAsync();

        Assert.Equal(2, recent.Count);
        for (var i = 1; i < recent.Count; i++)
            Assert.True(recent[i - 1].Timestamp >= recent[i].Timestamp);
    }

    [Fact]
    public async Task ProcessWorkItem_Issue_KnownCertificate_Processes()
    {
        await using var harness = await TestHarness.CreateAsync();
        var certificate = await harness.Service.RequestAsync("example.com");

        await harness.Worker.ProcessWorkItemAsync(
            new CertificateWorkItem(CertificateWorkActions.Issue, certificate.Id, DateTimeOffset.UtcNow),
            CancellationToken.None);

        Assert.Equal(["example.com"], harness.Issuer.RequestedHostnames);
    }

    [Fact]
    public async Task ProcessWorkItem_Issue_UnknownCertificate_DoesNothing()
    {
        await using var harness = await TestHarness.CreateAsync();

        await harness.Worker.ProcessWorkItemAsync(
            new CertificateWorkItem(CertificateWorkActions.Issue, Guid.NewGuid(), DateTimeOffset.UtcNow),
            CancellationToken.None);

        Assert.Empty(harness.Issuer.RequestedHostnames);
    }

    [Fact]
    public async Task ProcessWorkItem_Reconcile_Reconciles()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.Service.RequestAsync("example.com");

        await harness.Worker.ProcessWorkItemAsync(
            new CertificateWorkItem(CertificateWorkActions.Reconcile, null, DateTimeOffset.UtcNow),
            CancellationToken.None);

        Assert.Equal(["example.com"], harness.Issuer.RequestedHostnames);
    }

    [Fact]
    public async Task ProcessWorkItem_UnknownAction_DoesNothing()
    {
        await using var harness = await TestHarness.CreateAsync();

        await harness.Worker.ProcessWorkItemAsync(
            new CertificateWorkItem("nonsense", null, DateTimeOffset.UtcNow),
            CancellationToken.None);

        Assert.Empty(harness.Issuer.RequestedHostnames);
    }

    private sealed class TestHarness : IAsyncDisposable
    {
        private readonly string _dbPath;

        private TestHarness(string dbPath, CertificateService service, FakeCertificateIssuer issuer, FakeCertificateStore store, CertificateHistoryService history, CertificateWorker worker)
        {
            _dbPath = dbPath;
            Service = service;
            Issuer = issuer;
            Store = store;
            History = history;
            Worker = worker;
        }

        public CertificateService Service { get; }

        public FakeCertificateIssuer Issuer { get; }

        public FakeCertificateStore Store { get; }

        public CertificateHistoryService History { get; }

        public CertificateWorker Worker { get; }

        public static async Task<TestHarness> CreateAsync()
        {
            var dbPath = Path.Combine(Path.GetTempPath(), $"ghost-proxy-worker-tests-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            var factory = new TestDbContextFactory(options);
            using (var db = factory.CreateDbContext())
                db.Database.EnsureCreated();

            var store = new FakeCertificateStore();
            var history = new CertificateHistoryService(factory, NullLogger<CertificateHistoryService>.Instance);
            var service = new CertificateService(
                factory,
                store,
                Options.Create(new CertificateOptions()),
                new SettingsService(factory, NullLogger<SettingsService>.Instance),
                history,
                NullLogger<CertificateService>.Instance);
            var issuer = new FakeCertificateIssuer();
            var worker = new CertificateWorker(
                service,
                issuer,
                store,
                history,
                NullLogger<CertificateWorker>.Instance,
                new GhostProxyMetrics());

            return await Task.FromResult(new TestHarness(dbPath, service, issuer, store, history, worker));
        }

        public ValueTask DisposeAsync()
        {
            foreach (var path in new[] { _dbPath, $"{_dbPath}-shm", $"{_dbPath}-wal" })
            {
                if (File.Exists(path))
                    File.Delete(path);
            }

            return ValueTask.CompletedTask;
        }
    }
}

internal static class TestCertificates
{
    public static X509Certificate2 CreateSelfSigned(string hostname)
    {
        var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={hostname}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
    }
}

internal sealed class FakeDnsProvider : IDnsProvider
{
    public List<(string RecordName, IReadOnlyList<string> Values)> SetCalls { get; } = [];

    public List<(string RecordName, IReadOnlyList<string> Values)> DeleteCalls { get; } = [];

    public Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        SetCalls.Add((recordName, values));
        return Task.CompletedTask;
    }

    public Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default)
    {
        DeleteCalls.Add((recordName, values));
        return Task.CompletedTask;
    }
}

internal sealed class FakeCertificateStore : ICertificateStore
{
    public Dictionary<string, byte[]> Saved { get; } = [];

    public List<string> Deleted { get; } = [];

    public Dictionary<string, X509Certificate2> Certificates { get; } = [];

    public Task SaveAsync(string hostname, byte[] pfx, CancellationToken cancellationToken = default)
    {
        Saved[hostname] = pfx;
        return Task.CompletedTask;
    }

    public Task<X509Certificate2?> LoadAsync(string hostname, CancellationToken cancellationToken = default) =>
        Task.FromResult(Certificates.TryGetValue(hostname, out var certificate) ? certificate : null);

    public Task<IReadOnlyDictionary<string, X509Certificate2>> LoadAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, X509Certificate2>>(Certificates);

    public Task DeleteAsync(string hostname, CancellationToken cancellationToken = default)
    {
        Deleted.Add(hostname);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCertificateIssuer : ICertificateIssuer
{
    public List<string> RequestedHostnames { get; } = [];

    public Func<string, Task<CertificateIssueResult>>? Responder { get; set; }

    public Task<CertificateIssueResult> IssueAsync(string hostname, CancellationToken cancellationToken = default)
    {
        RequestedHostnames.Add(hostname);
        return Responder?.Invoke(hostname)
            ?? Task.FromResult(new CertificateIssueResult([1, 2, 3], DateTime.UtcNow.AddDays(90), "ABC123"));
    }
}