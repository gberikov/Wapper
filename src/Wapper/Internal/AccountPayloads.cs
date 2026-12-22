using System.Text.Json.Serialization;

namespace Wapper.Internal;

/// <summary>Wire shape of a business account.</summary>
internal sealed class WhatsAppAccountPayload
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Spelled as one word, which the naming policy would not produce.</summary>
    [JsonPropertyName("timezone_id")]
    public string? TimeZoneId { get; set; }

    [JsonPropertyName("message_template_namespace")]
    public string? MessageTemplateNamespace { get; set; }

    [JsonPropertyName("account_review_status")]
    public string? AccountReviewStatus { get; set; }

    [JsonPropertyName("business_verification_status")]
    public string? BusinessVerificationStatus { get; set; }

    [JsonPropertyName("country")]
    public string? Country { get; set; }

    [JsonPropertyName("ownership_type")]
    public string? OwnershipType { get; set; }

    [JsonPropertyName("primary_business_location")]
    public string? PrimaryBusinessLocation { get; set; }
}

/// <summary>Wire shape of the apps subscribed to an account's webhooks.</summary>
internal sealed class SubscribedAppListResponse
{
    [JsonPropertyName("data")]
    public List<SubscribedAppPayload>? Data { get; set; }
}

internal sealed class SubscribedAppPayload
{
    /// <summary>The app is one field deeper than the array it arrives in.</summary>
    [JsonPropertyName("whatsapp_business_api_data")]
    public SubscribedAppDataPayload? Data { get; set; }

    [JsonPropertyName("override_callback_uri")]
    public string? OverrideCallbackUri { get; set; }
}

internal sealed class SubscribedAppDataPayload
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("link")]
    public string? Link { get; set; }
}

/// <summary>
/// The Marketing Messages API fields of a business account, read from
/// <c>GET /{waba}?fields=…</c> and written to <c>POST /{waba}</c>.
/// </summary>
internal sealed class MarketingMessagesSettingsPayload
{
    [JsonPropertyName("marketing_messages_onboarding_status")]
    public string? OnboardingStatus { get; set; }

    [JsonPropertyName("disable_marketing_messages_on_cloud_api")]
    public bool? DisableMarketingMessagesOnCloudApi { get; set; }

    /// <summary>Kept as JSON; <c>CreativeFeatureMapping</c> reads and writes its shapes.</summary>
    [JsonPropertyName("degrees_of_freedom_spec")]
    public System.Text.Json.JsonElement? DegreesOfFreedomSpec { get; set; }
}

/// <summary>Wire shape of a phone number's business encryption key.</summary>
/// <remarks>Wrapped in a one-element array, like the business profile.</remarks>
internal sealed class BusinessEncryptionResponse
{
    [JsonPropertyName("data")]
    public List<BusinessEncryptionPayload>? Data { get; set; }
}

internal sealed class BusinessEncryptionPayload
{
    [JsonPropertyName("business_public_key")]
    public string? BusinessPublicKey { get; set; }

    [JsonPropertyName("business_public_key_signature_status")]
    public string? SignatureStatus { get; set; }
}
