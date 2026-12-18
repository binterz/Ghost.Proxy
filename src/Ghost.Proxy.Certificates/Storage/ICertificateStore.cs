using System.Security.Cryptography.X509Certificates;

namespace Ghost.Proxy.Certificates.Storage;

public interface ICertificateStore
{
    Task SaveAsync(string hostname, byte[] pfx, CancellationToken cancellationToken = default);

    Task<X509Certificate2?> LoadAsync(string hostname, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, X509Certificate2>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task DeleteAsync(string hostname, CancellationToken cancellationToken = default);
}