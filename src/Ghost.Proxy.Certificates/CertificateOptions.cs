namespace Ghost.Proxy.Certificates;

public class CertificateOptions
{
    public const string SectionName = "Certificates";

    public CertificateExecutionMode Mode { get; set; } = CertificateExecutionMode.Disabled;

    public AcmeOptions Acme { get; set; } = new();

    public ChallengeOptions Challenge { get; set; } = new();

    public CertificateStorageOptions Storage { get; set; } = new();

    public CertificateServiceBusOptions ServiceBus { get; set; } = new();

    public CertificateTlsOptions Tls { get; set; } = new();

    public int ReconcileIntervalMinutes { get; set; } = 10;

    public int RenewalThresholdDays { get; set; } = 30;

    public int ValidationPollSeconds { get; set; } = 5;

    public int ValidationTimeoutMinutes { get; set; } = 5;
}

public enum CertificateExecutionMode
{
    Disabled = 0,
    HostedService = 1,
    AzureFunction = 2,
}

public enum CertificateChallengeType
{
    Dns01 = 0,
    Http01 = 1,
}

public enum AcmeServer
{
    LetsEncryptStaging = 0,
    LetsEncryptProduction = 1,
    Custom = 2,
}

public class AcmeOptions
{
    public AcmeServer Server { get; set; } = AcmeServer.LetsEncryptStaging;

    public string? DirectoryUrl { get; set; }

    public string? ContactEmail { get; set; }

    public string AccountKeyPath { get; set; } = "certs/acme-account.key";
}

public class ChallengeOptions
{
    public CertificateChallengeType Type { get; set; } = CertificateChallengeType.Http01;
}

public class CertificateStorageOptions
{
    public string CertificateDirectory { get; set; } = "certs";

    public string PfxPassword { get; set; } = string.Empty;
}

public class CertificateServiceBusOptions
{
    public string? ConnectionString { get; set; }

    public string? QueueName { get; set; }
}

public class CertificateTlsOptions
{
    public bool Enabled { get; set; }

    public int Port { get; set; } = 5443;

    public int RefreshIntervalSeconds { get; set; } = 30;
}