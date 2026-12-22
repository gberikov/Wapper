using System.Text.Json.Serialization;

namespace Wapper.Internal;

/// <summary>
/// Wire shape of an alternate webhook callback URL. The body itself for an account, one level
/// down for a phone number.
/// </summary>
internal sealed class WebhookOverridePayload
{
    /// <summary>The longest address Meta takes.</summary>
    private const int MaxUrlLength = 200;

    /// <summary>Empty to remove a phone number's.</summary>
    [JsonPropertyName("override_callback_uri")]
    public string? OverrideCallbackUri { get; set; }

    [JsonPropertyName("verify_token")]
    public string? VerifyToken { get; set; }

    /// <summary>
    /// Checked before the call: Meta reports a bad address the same way as an endpoint that
    /// failed the handshake.
    /// </summary>
    public static WebhookOverridePayload Create(Uri callbackUrl, string verifyToken)
    {
        ArgumentNullException.ThrowIfNull(callbackUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(verifyToken);

        if (!callbackUrl.IsAbsoluteUri
            || callbackUrl.Scheme != Uri.UriSchemeHttps
            || callbackUrl.AbsoluteUri.Length > MaxUrlLength)
        {
            throw new ArgumentException(
                $"A callback URL is an absolute https address of at most {MaxUrlLength} characters.",
                nameof(callbackUrl));
        }

        return new() { OverrideCallbackUri = callbackUrl.AbsoluteUri, VerifyToken = verifyToken };
    }
}

/// <summary>Wire shape of a phone number's callback URL being set or removed.</summary>
internal sealed class PhoneNumberWebhookOverridePayload
{
    [JsonPropertyName("webhook_configuration")]
    public WebhookOverridePayload? WebhookConfiguration { get; set; }
}

/// <summary>Wire shape of the callback URLs that apply to a phone number.</summary>
internal sealed class WebhookCallbacksResponse
{
    [JsonPropertyName("webhook_configuration")]
    public WebhookCallbacksPayload? WebhookConfiguration { get; set; }
}

internal sealed class WebhookCallbacksPayload
{
    [JsonPropertyName("phone_number")]
    public string? PhoneNumber { get; set; }

    [JsonPropertyName("whatsapp_business_account")]
    public string? BusinessAccount { get; set; }

    [JsonPropertyName("application")]
    public string? Application { get; set; }
}
