namespace Ghost.Proxy.Core.Certificates;

/// <summary>
/// The kind of lifecycle event recorded in the certificate history log
/// (<see cref="CertificateEvent"/>). Append-only: one row per notable occurrence so a
/// certificate's full request/issuance timeline can be reviewed without external logs.
/// </summary>
public enum CertificateEventType
{
    /// <summary>A certificate was requested (or re-requested) via the UI/API.</summary>
    Requested = 0,

    /// <summary>A worker claimed the certificate and began issuance (maps to the Renewing status).</summary>
    Processing = 1,

    /// <summary>Issuance succeeded; the certificate is valid.</summary>
    Issued = 2,

    /// <summary>Issuance failed; <see cref="CertificateEvent.Message"/> carries the error.</summary>
    Failed = 3,

    /// <summary>An operator forced a retry/reset of a failed, issued, or stale row.</summary>
    RetryForced = 4,

    /// <summary>The certificate (and its PFX) was deleted. History rows are kept.</summary>
    Deleted = 5,
}