using Wapper.Media;

namespace Wapper.Messages;

/// <summary>
/// A message built from a template Meta has approved.
/// </summary>
/// <remarks>
/// The only kind of message a business may send outside the 24-hour customer service
/// window, and therefore the one that counts against the messaging tier.
/// </remarks>
public sealed record TemplateMessage
{
    /// <summary>Name of the approved template.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Language of the template, as a locale such as <c>en_US</c>. A template approved in one
    /// language cannot be sent in another.
    /// </summary>
    public required string Language { get; init; }

    /// <summary>The values filled into the template's placeholders.</summary>
    public IReadOnlyList<TemplateComponent> Components { get; init; } = [];
}

/// <summary>Which part of a template a set of values belongs to.</summary>
public enum TemplateComponentType
{
    /// <summary>The banner at the top.</summary>
    Header,

    /// <summary>The main text.</summary>
    Body,

    /// <summary>One of the buttons.</summary>
    Button,

    /// <summary>The cards of a carousel.</summary>
    Carousel,

    /// <summary>When a limited-time offer ends.</summary>
    LimitedTimeOffer,
}

/// <summary>The values for one part of a template.</summary>
public sealed record TemplateComponent
{
    /// <summary>Which part of the template.</summary>
    public required TemplateComponentType Type { get; init; }

    /// <summary>The values, in the order the placeholders appear.</summary>
    public IReadOnlyList<TemplateParameter> Parameters { get; init; } = [];

    /// <summary>
    /// For a button, which kind it is: <c>quick_reply</c>, <c>url</c>, <c>copy_code</c>,
    /// <c>flow</c>, <c>CATALOG</c> or <c>mpm</c>.
    /// </summary>
    public string? SubType { get; init; }

    /// <summary>
    /// For a button, its position, counting from zero. Required, and Meta matches on it
    /// rather than on the label.
    /// </summary>
    public int? Index { get; init; }

    /// <summary>For a carousel, the values of its cards, in the order they appear.</summary>
    public IReadOnlyList<TemplateCardValues> Cards { get; init; } = [];

    /// <summary>The header of a template, filled with the given values.</summary>
    public static TemplateComponent Header(params TemplateParameter[] parameters) =>
        new() { Type = TemplateComponentType.Header, Parameters = parameters };

    /// <summary>The body of a template, filled with the given values.</summary>
    public static TemplateComponent Body(params TemplateParameter[] parameters) =>
        new() { Type = TemplateComponentType.Body, Parameters = parameters };

    /// <summary>A quick-reply button, carrying the payload that comes back on the webhook.</summary>
    public static TemplateComponent QuickReplyButton(int index, string payload) => new()
    {
        Type = TemplateComponentType.Button,
        SubType = "quick_reply",
        Index = index,
        Parameters = [TemplateParameter.FromPayload(payload)],
    };

    /// <summary>A URL button, carrying the part appended to the template's base link.</summary>
    public static TemplateComponent UrlButton(int index, string suffix) => new()
    {
        Type = TemplateComponentType.Button,
        SubType = "url",
        Index = index,
        Parameters = [TemplateParameter.FromText(suffix)],
    };

    /// <summary>
    /// A copy-code button, carrying the code the customer copies.
    /// </summary>
    /// <remarks>
    /// The template declares a sample at review time; this is the real one, per message.
    /// </remarks>
    public static TemplateComponent CopyCodeButton(int index, string code) => new()
    {
        Type = TemplateComponentType.Button,
        SubType = "copy_code",
        Index = index,
        Parameters = [TemplateParameter.FromCouponCode(code)],
    };

    /// <summary>
    /// A button that opens a Flow. Needed on every send of a template that has one.
    /// </summary>
    /// <param name="index">The button's position among all the template's buttons.</param>
    /// <param name="flowToken">
    /// Your own token for this send, echoed back untouched on the <c>FlowReply</c>. Generate one
    /// per send and store what it means: it is all that ties a submission to the customer.
    /// </param>
    /// <param name="dataJson">
    /// Values to hand the first screen, as a non-empty JSON object. The shape is the Flow's own.
    /// Leave it unset when the template's button uses <see cref="FlowAction.DataExchange"/>: the
    /// Flow's endpoint supplies the first screen, and Meta refuses data beside it.
    /// </param>
    public static TemplateComponent FlowButton(int index, string flowToken, string? dataJson = null) => new()
    {
        Type = TemplateComponentType.Button,
        SubType = "flow",
        Index = index,
        Parameters = [TemplateParameter.FromFlow(flowToken, dataJson)],
    };

    /// <summary>
    /// A button that opens the catalog connected to the account.
    /// </summary>
    /// <param name="index">The button's position among all the template's buttons.</param>
    /// <param name="thumbnailProductId">
    /// The product whose picture tops the message: your own SKU, as in
    /// <see cref="ProductMessage.ProductId"/>. Left out, it is the first one in the catalog.
    /// </param>
    public static TemplateComponent CatalogButton(int index, string? thumbnailProductId = null) => new()
    {
        Type = TemplateComponentType.Button,
        SubType = "CATALOG",
        Index = index,
        Parameters = thumbnailProductId is null ? [] : [TemplateParameter.FromProducts(thumbnailProductId)],
    };

    /// <summary>
    /// A button that opens a list of products. Needed on every send of a template that has one.
    /// </summary>
    /// <param name="index">The button's position among all the template's buttons.</param>
    /// <param name="thumbnailProductId">
    /// The product whose picture tops the message: your own SKU, as in
    /// <see cref="ProductMessage.ProductId"/>.
    /// </param>
    /// <param name="sections">Up to 10 sections, holding 30 products between them at most.</param>
    public static TemplateComponent ProductListButton(
        int index,
        string thumbnailProductId,
        IReadOnlyList<ProductSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        return new()
        {
            Type = TemplateComponentType.Button,
            SubType = "mpm",
            Index = index,
            Parameters = [TemplateParameter.FromProducts(thumbnailProductId, sections)],
        };
    }

    /// <summary>When a limited-time offer ends, which the message counts down to.</summary>
    public static TemplateComponent LimitedTimeOffer(DateTimeOffset expiresAt) => new()
    {
        Type = TemplateComponentType.LimitedTimeOffer,
        Parameters = [TemplateParameter.FromExpiry(expiresAt)],
    };

    /// <summary>
    /// The cards of a carousel, in the order they appear.
    /// </summary>
    /// <remarks>
    /// For pictures and videos, exactly as many as the template was approved with. For
    /// products, up to ten whatever the template has.
    /// </remarks>
    public static TemplateComponent Carousel(params IReadOnlyList<TemplateCardValues> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return new() { Type = TemplateComponentType.Carousel, Cards = cards };
    }
}

/// <summary>The values for one card of a carousel template.</summary>
/// <remarks>
/// Built from the same components as the template itself: <see cref="TemplateComponent.Header"/>,
/// <see cref="TemplateComponent.Body"/> and the buttons, whose positions are counted within the
/// card. Give each card's quick reply a payload of its own: the label is the same on every card,
/// so without one there is no telling which card was tapped.
/// </remarks>
public sealed record TemplateCardValues
{
    /// <summary>The values for one card.</summary>
    public TemplateCardValues(params IReadOnlyList<TemplateComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        Components = components;
    }

    /// <summary>The values for the parts of the card.</summary>
    public IReadOnlyList<TemplateComponent> Components { get; init; }
}

/// <summary>One value filled into a template placeholder.</summary>
public sealed record TemplateParameter
{
    private TemplateParameter(string type)
    {
        Type = type;
    }

    /// <summary>Which kind of value this is.</summary>
    public string Type { get; }

    /// <summary>
    /// The placeholder this fills, for a template that uses named parameters rather than
    /// numbered ones.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>The text, for a text parameter.</summary>
    public string? Text { get; init; }

    /// <summary>The media, for an image, video or document parameter.</summary>
    public MediaSource? Media { get; init; }

    /// <summary>The name the recipient sees, for a document parameter.</summary>
    public string? FileName { get; private init; }

    /// <summary>The amount, for a currency parameter.</summary>
    public TemplateCurrency? Currency { get; init; }

    /// <summary>The moment, for a date and time parameter.</summary>
    public string? DateTimeText { get; init; }

    /// <summary>What comes back on the webhook, for a quick-reply button.</summary>
    public string? PayloadValue { get; init; }

    /// <summary>The code, for a copy-code button.</summary>
    public string? CouponCode { get; init; }

    /// <summary>The token the reply comes back with, for a Flow button.</summary>
    public string? FlowToken { get; private init; }

    /// <summary>What the Flow's first screen is handed, as a JSON object, for a Flow button.</summary>
    public string? FlowDataJson { get; private init; }

    /// <summary>The point, for a template whose header is a map.</summary>
    public Location? Location { get; init; }

    /// <summary>The catalog the product is in, for a product header.</summary>
    public string? CatalogId { get; private init; }

    /// <summary>The product, for a product header.</summary>
    public string? ProductId { get; private init; }

    /// <summary>The product whose picture is shown, for a catalog or product list button.</summary>
    public string? ThumbnailProductId { get; private init; }

    /// <summary>The products, for a product list button.</summary>
    public IReadOnlyList<ProductSection>? Sections { get; private init; }

    /// <summary>When the offer ends, for a limited-time offer.</summary>
    public DateTimeOffset? ExpiresAt { get; private init; }

    /// <summary>A piece of text.</summary>
    public static TemplateParameter FromText(string text, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new TemplateParameter("text") { Text = text, Name = name };
    }

    /// <summary>An image, for a template whose header is an image.</summary>
    public static TemplateParameter FromImage(MediaSource media, string? name = null) =>
        new("image") { Media = media, Name = name };

    /// <summary>A video, for a template whose header is a video.</summary>
    public static TemplateParameter FromVideo(MediaSource media, string? name = null) =>
        new("video") { Media = media, Name = name };

    /// <summary>A document, for a template whose header is a document.</summary>
    /// <param name="media">The file.</param>
    /// <param name="name">The placeholder this fills, not the name of the file.</param>
    /// <param name="fileName">
    /// The name the recipient sees and saves it under, with its extension.
    /// </param>
    public static TemplateParameter FromDocument(
        MediaSource media,
        string? name = null,
        string? fileName = null) =>
        new("document") { Media = media, Name = name, FileName = fileName };

    /// <summary>
    /// An amount of money, which WhatsApp formats for the recipient's locale.
    /// </summary>
    public static TemplateParameter FromMoney(TemplateCurrency currency, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(currency);
        return new TemplateParameter("currency") { Currency = currency, Name = name };
    }

    /// <summary>
    /// A moment in time.
    /// </summary>
    /// <remarks>
    /// WhatsApp only ever shows the text given here. It does not localise it, whatever the
    /// structured fields in the older documentation imply, so format it for the recipient
    /// before sending.
    /// </remarks>
    public static TemplateParameter FromDateTime(string formatted, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formatted);
        return new TemplateParameter("date_time") { DateTimeText = formatted, Name = name };
    }

    /// <summary>The payload a quick-reply button sends back.</summary>
    public static TemplateParameter FromPayload(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new TemplateParameter("payload") { PayloadValue = payload };
    }

    /// <summary>The code a copy-code button puts on the clipboard.</summary>
    public static TemplateParameter FromCouponCode(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new TemplateParameter("coupon_code") { CouponCode = code };
    }

    /// <summary>What a Flow button opens the Flow with.</summary>
    /// <param name="flowToken"><inheritdoc cref="TemplateComponent.FlowButton" path="/param[@name='flowToken']" /></param>
    /// <param name="dataJson"><inheritdoc cref="TemplateComponent.FlowButton" path="/param[@name='dataJson']" /></param>
    public static TemplateParameter FromFlow(string flowToken, string? dataJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(flowToken);
        return new TemplateParameter("action") { FlowToken = flowToken, FlowDataJson = dataJson };
    }

    /// <summary>A product, for a template or a card whose header is a product.</summary>
    /// <param name="catalogId">The catalog it is in, connected to the account.</param>
    /// <param name="productId">Your own SKU, as in <see cref="ProductMessage.ProductId"/>.</param>
    public static TemplateParameter FromProduct(string catalogId, string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogId);
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        return new TemplateParameter("product") { CatalogId = catalogId, ProductId = productId };
    }

    internal static TemplateParameter FromProducts(
        string thumbnailProductId,
        IReadOnlyList<ProductSection>? sections = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbnailProductId);
        return new TemplateParameter("action") { ThumbnailProductId = thumbnailProductId, Sections = sections };
    }

    internal static TemplateParameter FromExpiry(DateTimeOffset expiresAt) =>
        new("limited_time_offer") { ExpiresAt = expiresAt };

    /// <summary>
    /// A point on the map, for a template whose header is a location.
    /// </summary>
    /// <remarks>
    /// The template declares only that it has a map; where it points is supplied per message,
    /// here. WhatsApp shows the name and address rather than the coordinates, so a location
    /// with neither renders as a bare pin.
    /// </remarks>
    public static TemplateParameter FromLocation(Location location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return new TemplateParameter("location") { Location = location };
    }
}

/// <summary>An amount of money for a template placeholder.</summary>
public sealed record TemplateCurrency
{
    /// <summary>What to show if WhatsApp cannot format the amount itself.</summary>
    public required string FallbackValue { get; init; }

    /// <summary>Three-letter currency code, such as <c>USD</c>.</summary>
    public required string Code { get; init; }

    /// <summary>
    /// The amount multiplied by 1000. Meta takes it as an integer to avoid rounding, so
    /// 12.34 is sent as 12340.
    /// </summary>
    public required long AmountInThousandths { get; init; }

    /// <summary>An amount, converted to the thousandths Meta expects.</summary>
    public static TemplateCurrency FromDecimal(decimal amount, string code, string fallback) => new()
    {
        FallbackValue = fallback,
        Code = code,
        AmountInThousandths = (long)Math.Round(amount * 1000m, MidpointRounding.AwayFromZero),
    };
}
