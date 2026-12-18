namespace Ghost.Proxy.Core.Certificates;

public enum CertificateStatus
{
    Pending = 0,
    Issued = 1,
    Renewing = 2,
    Failed = 3
}