namespace Wapper.Accounts;

/// <summary>What Meta's policy review decided about an account.</summary>
public enum AccountReviewStatus
{
    /// <summary>A status this library does not know about yet.</summary>
    Unknown,

    /// <summary>The account may be used.</summary>
    Approved,

    /// <summary>The review was put off.</summary>
    Deferred,

    /// <summary>Not decided yet.</summary>
    Pending,

    /// <summary>The account was turned down.</summary>
    Rejected,
}

/// <summary>Where the verification of the business that owns an account stands.</summary>
public enum BusinessVerificationStatus
{
    /// <summary>A status this library does not know about yet.</summary>
    Unknown,

    /// <summary>The verification ran out.</summary>
    Expired,

    /// <summary>The verification failed.</summary>
    Failed,

    /// <summary>The business cannot be verified.</summary>
    Ineligible,

    /// <summary>The business has not been verified.</summary>
    NotVerified,

    /// <summary>Under review.</summary>
    Pending,

    /// <summary>Meta needs more information from the business.</summary>
    PendingNeedMoreInfo,

    /// <summary>Started and not yet submitted.</summary>
    PendingSubmission,

    /// <summary>The verification was turned down.</summary>
    Rejected,

    /// <summary>The verification was taken back.</summary>
    Revoked,

    /// <summary>The business is verified.</summary>
    Verified,
}

/// <summary>Who owns an account, as seen from the business behind the access token.</summary>
public enum AccountOwnershipType
{
    /// <summary>A value this library does not know about yet.</summary>
    Unknown,

    /// <summary>A client's account, shared with this business.</summary>
    ClientOwned,

    /// <summary>An account held on behalf of a client.</summary>
    OnBehalfOf,

    /// <summary>The business's own.</summary>
    Self,
}

/// <summary>
/// A WhatsApp Business Account, which Meta now calls a Messaging account.
/// </summary>
public sealed record WhatsAppAccount
{
    /// <summary>Its identifier.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown in WhatsApp Manager.</summary>
    public string? Name { get; init; }

    /// <summary>Meta's own number for the time zone. Not an IANA or Windows name.</summary>
    public string? TimeZoneId { get; init; }

    /// <summary>The namespace its templates belong to.</summary>
    public string? MessageTemplateNamespace { get; init; }

    /// <summary>What Meta's policy review decided.</summary>
    public AccountReviewStatus ReviewStatus { get; init; }

    /// <summary>The review status exactly as Meta wrote it, for one not known here yet.</summary>
    public string? RawReviewStatus { get; init; }

    /// <summary>Whether the business that owns it is verified.</summary>
    public BusinessVerificationStatus BusinessVerificationStatus { get; init; }

    /// <summary>The verification status exactly as Meta wrote it, for one not known here yet.</summary>
    public string? RawBusinessVerificationStatus { get; init; }

    /// <summary>The country of the business.</summary>
    public string? Country { get; init; }

    /// <summary>Who owns it.</summary>
    public AccountOwnershipType OwnershipType { get; init; }

    /// <summary>The ownership exactly as Meta wrote it, for one not known here yet.</summary>
    public string? RawOwnershipType { get; init; }

    /// <summary>The primary location of the business.</summary>
    public string? PrimaryBusinessLocation { get; init; }
}
