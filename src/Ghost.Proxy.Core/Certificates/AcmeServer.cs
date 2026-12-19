namespace Ghost.Proxy.Core.Certificates;

public enum AcmeServer
{
    LetsEncryptStaging = 0,
    LetsEncryptProduction = 1,
    Custom = 2,
}