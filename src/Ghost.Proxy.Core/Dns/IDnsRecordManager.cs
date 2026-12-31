namespace Ghost.Proxy.Core.Dns;

public interface IDnsRecordManager
{
    Task<IReadOnlyList<DnsRecord>> ListRecordsAsync(CancellationToken cancellationToken = default);

    Task CreateRecordAsync(DnsRecordInput record, CancellationToken cancellationToken = default);

    Task UpdateRecordAsync(string id, DnsRecordInput record, CancellationToken cancellationToken = default);

    Task DeleteRecordAsync(string id, CancellationToken cancellationToken = default);
}