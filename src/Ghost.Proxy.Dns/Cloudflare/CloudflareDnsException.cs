namespace Ghost.Proxy.Dns.Cloudflare;

public sealed class CloudflareDnsException : Exception
{
    public CloudflareDnsException(string message)
        : base(message)
    {
    }

    public CloudflareDnsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}