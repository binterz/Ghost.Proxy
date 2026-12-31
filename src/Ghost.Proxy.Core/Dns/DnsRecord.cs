namespace Ghost.Proxy.Core.Dns;

public sealed record DnsRecord(
    string Id,
    string Name,
    string Type,
    string Content,
    int Ttl,
    int? Priority,
    bool? Proxied,
    bool IsEditable);

public sealed record DnsRecordInput(
    string Name,
    string Type,
    string Content,
    int Ttl,
    int? Priority,
    bool? Proxied);