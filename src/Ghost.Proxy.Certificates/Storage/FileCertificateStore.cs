using System.Security.Cryptography.X509Certificates;
using Ghost.Proxy.Certificates.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Storage;

public sealed class FileCertificateStore : ICertificateStore
{
    private readonly string _directory;
    private readonly string _password;
    private readonly ILogger<FileCertificateStore> _logger;

    public FileCertificateStore(IOptions<CertificateOptions> options, ILogger<FileCertificateStore> logger)
    {
        _directory = options.Value.Storage.CertificateDirectory;
        _password = options.Value.Storage.PfxPassword;
        _logger = logger;
    }

    public async Task SaveAsync(string hostname, byte[] pfx, CancellationToken cancellationToken = default)
    {
        var path = GetPath(hostname);

        System.IO.Directory.CreateDirectory(_directory);

        var temporaryPath = $"{path}.tmp";
        await File.WriteAllBytesAsync(temporaryPath, pfx, cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);
    }

    public Task<X509Certificate2?> LoadAsync(string hostname, CancellationToken cancellationToken = default)
    {
        var path = GetPath(hostname);
        if (!File.Exists(path))
            return Task.FromResult<X509Certificate2?>(null);

        return Task.FromResult<X509Certificate2?>(LoadCertificate(path));
    }

    public Task<IReadOnlyDictionary<string, X509Certificate2>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        var certificates = new Dictionary<string, X509Certificate2>(StringComparer.OrdinalIgnoreCase);

        if (System.IO.Directory.Exists(_directory))
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(_directory, "*.pfx"))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var hostname = Path.GetFileNameWithoutExtension(file);
                try
                {
                    certificates[hostname] = LoadCertificate(file);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Skipping unreadable certificate file '{Path}'.", file);
                }
            }
        }

        return Task.FromResult<IReadOnlyDictionary<string, X509Certificate2>>(certificates);
    }

    public Task DeleteAsync(string hostname, CancellationToken cancellationToken = default)
    {
        var path = GetPath(hostname);
        if (File.Exists(path))
            File.Delete(path);

        return Task.CompletedTask;
    }

    private X509Certificate2 LoadCertificate(string path) =>
        X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(path), _password);

    private string GetPath(string hostname)
    {
        if (!HostnameValidator.IsValid(hostname))
            throw new ArgumentException($"'{hostname}' is not a valid hostname.", nameof(hostname));

        return Path.Combine(_directory, $"{HostnameValidator.Normalize(hostname)}.pfx");
    }
}