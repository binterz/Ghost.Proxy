namespace Ghost.Proxy.Dns.Technitium;

public sealed class TechnitiumDnsException : Exception
{
    public TechnitiumDnsException(string message)
        : base(message)
    {
    }

    public TechnitiumDnsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}