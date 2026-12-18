using System.Collections.Concurrent;

namespace Ghost.Proxy.Certificates.Issuance;

public interface IHttp01ChallengeStore
{
    void Set(string token, string keyAuthorization);

    void Remove(string token);

    string? TryGet(string token);
}

public sealed class InMemoryHttp01ChallengeStore : IHttp01ChallengeStore
{
    private readonly ConcurrentDictionary<string, string> _tokens = new();

    public void Set(string token, string keyAuthorization) =>
        _tokens[token] = keyAuthorization;

    public void Remove(string token) =>
        _tokens.TryRemove(token, out _);

    public string? TryGet(string token) =>
        _tokens.TryGetValue(token, out var value) ? value : null;
}