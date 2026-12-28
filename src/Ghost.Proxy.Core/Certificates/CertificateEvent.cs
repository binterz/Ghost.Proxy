namespace Ghost.Proxy.Core.Certificates;

/// <summary>
/// An append-only entry in a certificate's request/issuance history. One row per notable
/// lifecycle occurrence, so the full timeline (requested → processing → issued/failed, plus
/// forced retries and deletion) can be reviewed from the database/UI without external logs.
/// </summary>
/// <remarks>
/// <see cref="CertificateId"/> is intentionally a plain column (no foreign key): history must
/// survive deletion of the <see cref="ManagedCertificate"/> so issues can still be reviewed
/// afterwards. <see cref="Hostname"/> is denormalised for the same reason.
/// </remarks>
public class CertificateEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The certificate this event relates to (kept even if the certificate is deleted).</summary>
    public Guid CertificateId { get; set; }

    /// <summary>Denormalised hostname so history stays readable after the certificate is deleted.</summary>
    public string Hostname { get; set; } = string.Empty;

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    public CertificateEventType EventType { get; set; }

    /// <summary>Optional detail — e.g. the error for <see cref="CertificateEventType.Failed"/>.</summary>
    public string? Message { get; set; }
}