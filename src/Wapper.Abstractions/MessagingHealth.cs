namespace Wapper;

/// <summary>Whether a thing involved in sending a message is in a state to do so.</summary>
public enum MessagingAvailability
{
    /// <summary>A state this library does not know about yet.</summary>
    Unknown,

    /// <summary>Everything it needs is in place.</summary>
    Available,

    /// <summary>Usable, with caveats that are spelled out alongside.</summary>
    Limited,

    /// <summary>Something is missing, and the errors alongside say what.</summary>
    Blocked,
}

/// <summary>Whether a phone number or a Flow can be sent with, and what is stopping it if not.</summary>
/// <remarks>
/// A send involves the phone number or the Flow, the WhatsApp Business Account, the business
/// portfolio and the Meta app, and any of them can be the reason it is refused.
/// </remarks>
public sealed record MessagingHealth
{
    /// <summary>The verdict over all of them.</summary>
    public MessagingAvailability CanSendMessage { get; init; }

    /// <summary>The raw verdict, in case Meta sent one this library does not know.</summary>
    public string? RawCanSendMessage { get; init; }

    /// <summary>Each thing involved, and its own verdict.</summary>
    public IReadOnlyList<MessagingHealthEntity> Entities { get; init; } = [];
}

/// <summary>One thing that has to be healthy for a message to be sent.</summary>
public sealed record MessagingHealthEntity
{
    /// <summary>
    /// <c>PHONE_NUMBER</c>, <c>FLOW</c>, <c>WABA</c>, <c>BUSINESS</c> or <c>APP</c>.
    /// </summary>
    public string? EntityType { get; init; }

    /// <summary>Identifier of that thing.</summary>
    public string? Id { get; init; }

    /// <summary>Whether it is in a state to send.</summary>
    public MessagingAvailability CanSendMessage { get; init; }

    /// <summary>The raw verdict, in case Meta sent one this library does not know.</summary>
    public string? RawCanSendMessage { get; init; }

    /// <summary>What is wrong, when it is blocked.</summary>
    public IReadOnlyList<MessagingHealthError> Errors { get; init; } = [];

    /// <summary>What the caveats are, when it is only limited.</summary>
    public IReadOnlyList<string> AdditionalInfo { get; init; } = [];
}

/// <summary>Something standing in the way of a send.</summary>
public sealed record MessagingHealthError
{
    /// <summary>Meta's error code.</summary>
    public int Code { get; init; }

    /// <summary>What is wrong.</summary>
    public string? Description { get; init; }

    /// <summary>Where to read about fixing it.</summary>
    public string? PossibleSolution { get; init; }
}
