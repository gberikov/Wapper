namespace Wapper.Webhooks;

/// <summary>Which part of a marketing message was tapped.</summary>
public enum MarketingClickComponent
{
    /// <summary>Not said, or something this library does not recognise.</summary>
    Unknown,

    /// <summary>The call-to-action button.</summary>
    CallToAction,

    /// <summary>The message body.</summary>
    Body,
}

/// <summary>
/// A customer tapped a link in a marketing message sent through the Marketing Messages API.
/// </summary>
/// <remarks>
/// <para>
/// Arrives on the <c>messages</c> field as a <c>user_actions</c> item, for messages sent in
/// the last seven days. Meta has it in limited availability. It names neither the message nor
/// the customer: <see cref="ClickId"/> is what ties it to anything, because Meta appends the
/// same value to the URL the customer lands on.
/// </para>
/// <para>
/// Another action type on the same array, should Meta add one, arrives as an
/// <see cref="UnknownEvent"/> with its body.
/// </para>
/// </remarks>
public sealed record MarketingLinkClicked : WhatsAppEvent
{
    /// <summary>What was tapped.</summary>
    public MarketingClickComponent Component { get; init; }

    /// <summary>The raw <c>click_component</c>, in case Meta sent one this library does not know.</summary>
    public string? RawComponent { get; init; }

    /// <summary>The click, as Meta appends it to the landing page URL.</summary>
    public string? ClickId { get; init; }

    /// <summary>The catalog product, when one was assigned in Ads Manager or the Marketing API.</summary>
    public string? ProductId { get; init; }

    /// <summary>Meta's own token for processing the click. Opaque.</summary>
    public string? TrackingToken { get; init; }
}
