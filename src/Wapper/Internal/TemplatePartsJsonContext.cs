using System.Text.Json.Serialization;

namespace Wapper.Internal;

/// <summary>
/// The cards of a carousel and the limited-time offer of a template.
/// </summary>
/// <remarks>
/// Strict where <see cref="WhatsAppJsonContext"/> is lenient: a field this library does not know
/// fails the read. An edit replaces the components wholesale, so a field skipped here would be
/// erased at Meta; the component is kept whole as an unknown one instead.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(List<TemplateCardDefinitionPayload>))]
[JsonSerializable(typeof(TemplateLimitedTimeOfferPayload))]
internal sealed partial class TemplatePartsJsonContext : JsonSerializerContext;
