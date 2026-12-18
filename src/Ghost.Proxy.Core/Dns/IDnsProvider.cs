namespace Ghost.Proxy.Core.Dns;

public interface IDnsProvider
{
    Task SetTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default);

    Task DeleteTxtRecordsAsync(string recordName, IReadOnlyList<string> values, CancellationToken cancellationToken = default);
}