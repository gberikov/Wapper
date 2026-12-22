namespace Wapper.Messages;

/// <summary>
/// A message with 2 to 10 cards side by side, sent without a template.
/// </summary>
/// <remarks>
/// Every card has the same kind of button and the same number of them. For products from a
/// catalog use <see cref="ProductCarouselMessage"/>.
/// </remarks>
public sealed record CarouselMessage
{
    /// <summary>The text above the cards. Up to 1024 characters.</summary>
    public required string Body { get; init; }

    /// <summary>The cards, left to right.</summary>
    public required IReadOnlyList<CarouselCard> Cards { get; init; }
}

/// <summary>
/// One card: a picture or a video, and either a button that opens a link or quick replies.
/// </summary>
public sealed record CarouselCard
{
    /// <summary>The picture or the video. No other header is accepted here.</summary>
    public required InteractiveHeader Header { get; init; }

    /// <summary>Optional text, up to 160 characters and two line breaks.</summary>
    public string? Body { get; init; }

    /// <summary>
    /// The label on the button that opens <see cref="Url"/>. Up to 20 characters.
    /// </summary>
    public string? ButtonText { get; init; }

    /// <summary>Where the button leads. Set with <see cref="ButtonText"/>.</summary>
    public Uri? Url { get; init; }

    /// <summary>Quick replies, instead of a link.</summary>
    public IReadOnlyList<ReplyButton>? Buttons { get; init; }
}