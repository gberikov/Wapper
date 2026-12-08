using System.Collections.ObjectModel;

namespace Wapper.Templates;

/// <summary>
/// The automatic creative optimizations Meta applies to marketing templates sent through the
/// Marketing Messages API, by the key Meta names them with.
/// </summary>
/// <remarks>
/// <para>
/// Meta changes how such a message looks — filters on the header image, a headline pulled
/// out of the body, reformatted text, catalog products appended — and picks whichever variant
/// earns the most clicks. Every one is a key in <c>creative_features_spec</c>, opted in or
/// out on a template or on the whole account.
/// </para>
/// <para>
/// Meta adds keys without notice, so a key is a plain string and these are only the ones
/// known when this release was built. A key it adds later is opted in by default on
/// templates: an application that wants a predictable rendering re-applies
/// <see cref="CreativeFeatureSet.OptOutAll"/> after upgrading this package.
/// </para>
/// </remarks>
public static class CreativeFeature
{
    /// <summary>Adjusts the brightness and contrast of the header image.</summary>
    public const string ImageBrightnessAndContrast = "image_brightness_and_contrast";

    /// <summary>Filters and touches up the header image.</summary>
    public const string ImageTouchups = "image_touchups";

    /// <summary>Writes text from the message over the image. Paused by Meta for now.</summary>
    public const string AddTextOverlay = "add_text_overlay";

    /// <summary>Turns the header image into an animation. Paused by Meta for now.</summary>
    public const string ImageAnimation = "image_animation";

    /// <summary>Generates a new background for the image. Paused by Meta for now.</summary>
    public const string ImageBackgroundGeneration = "image_background_gen";

    /// <summary>Puts a promotion such as "30% off" from the message onto the image.</summary>
    public const string AutoPromotionTag = "auto_promotion_tag";

    /// <summary>Pulls a headline out of the body text.</summary>
    public const string TextExtractionForHeadline = "text_extraction_for_headline";

    /// <summary>Pulls a title for the tap target out of the body text.</summary>
    public const string TextExtractionForTapTarget = "text_extraction_for_tap_target";

    /// <summary>Appends catalog products to a single-image message.</summary>
    public const string ProductExtensions = "product_extensions";

    /// <summary>Reformats the text — spacing, bold phrases — without changing the words.</summary>
    public const string TextFormattingOptimization = "text_formatting_optimization";

    /// <summary>
    /// Turns promotional phrases in the body into links to the call to action, and shortens
    /// or formats the links already there.
    /// </summary>
    public const string HyperlinkFormatting = "hyperlink_formatting";

    /// <summary>Pads the header image with colour to bring it to a better aspect ratio.</summary>
    public const string ImageBanner = "image_banner";

    /// <summary>Appends a card with the business profile after a single-image message.</summary>
    public const string ImageEndCard = "image_end_card";

    /// <summary>Rewrites the call-to-action button text to match the message.</summary>
    public const string DynamicCtaText = "dynamic_cta_text";

    /// <summary>
    /// Every key above, in the order Meta returns them on a template read. The last four are
    /// not in Meta's reference yet: they were read back from live templates in December 2026.
    /// </summary>
    public static IReadOnlyList<string> Known { get; } =
    [
        ImageBrightnessAndContrast,
        ImageTouchups,
        AddTextOverlay,
        ImageAnimation,
        ImageBackgroundGeneration,
        AutoPromotionTag,
        TextExtractionForHeadline,
        TextExtractionForTapTarget,
        ProductExtensions,
        TextFormattingOptimization,
        HyperlinkFormatting,
        ImageBanner,
        ImageEndCard,
        DynamicCtaText,
    ];
}

/// <summary>Whether one creative optimization may be applied.</summary>
public enum CreativeFeatureEnrollment
{
    /// <summary>
    /// Something Meta returned that this library does not recognise. Never written back, so
    /// Meta keeps whatever it has.
    /// </summary>
    Unknown,

    /// <summary>The optimization may be applied.</summary>
    OptIn,

    /// <summary>The optimization is not applied.</summary>
    OptOut,
}

/// <summary>
/// The creative optimizations of a template or of a whole account, keyed by the names in
/// <see cref="CreativeFeature"/> — or any other name Meta uses.
/// </summary>
/// <remarks>
/// A write sends only the keys present here, and Meta leaves the rest as they are. Keys whose
/// value is <see cref="CreativeFeatureEnrollment.Unknown"/> are skipped, so a set read from
/// Meta can be written back whole without guessing at values this library does not know.
/// </remarks>
public sealed record CreativeFeatureSet
{
    private readonly IReadOnlyDictionary<string, CreativeFeatureEnrollment> features =
        ReadOnlyDictionary<string, CreativeFeatureEnrollment>.Empty;

    /// <summary>A set with nothing in it.</summary>
    public static CreativeFeatureSet Empty { get; } = new();

    /// <summary>
    /// Each optimization and whether it may be applied. Keys are lower case, as Meta takes
    /// them; whatever case they are given in is lowered.
    /// </summary>
    public IReadOnlyDictionary<string, CreativeFeatureEnrollment> Features
    {
        get => features;
        init
        {
            ArgumentNullException.ThrowIfNull(value);

            var normalized = new Dictionary<string, CreativeFeatureEnrollment>(StringComparer.Ordinal);
            foreach (var (key, enrollment) in value)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(key);
                normalized[key.ToLowerInvariant()] = enrollment;
            }

            features = new ReadOnlyDictionary<string, CreativeFeatureEnrollment>(normalized);
        }
    }

    /// <summary>
    /// Every optimization in <see cref="CreativeFeature.Known"/> switched off: the header
    /// image, the text and the layout go out exactly as the template has them.
    /// </summary>
    public static CreativeFeatureSet OptOutAll() => new()
    {
        Features = CreativeFeature.Known.ToDictionary(
            key => key,
            _ => CreativeFeatureEnrollment.OptOut,
            StringComparer.Ordinal),
    };

    /// <summary>A copy with one optimization set.</summary>
    /// <param name="key">Its key, such as <see cref="CreativeFeature.ImageTouchups"/>.</param>
    /// <param name="enrollment">Opted in or out.</param>
    public CreativeFeatureSet With(string key, CreativeFeatureEnrollment enrollment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (enrollment is not (CreativeFeatureEnrollment.OptIn or CreativeFeatureEnrollment.OptOut))
        {
            throw new ArgumentException(
                "An optimization is set to OptIn or OptOut; Unknown only describes a value read " +
                "from Meta.",
                nameof(enrollment));
        }

        var copy = new Dictionary<string, CreativeFeatureEnrollment>(features, StringComparer.Ordinal)
        {
            [key.ToLowerInvariant()] = enrollment,
        };

        return this with { Features = copy };
    }
}
