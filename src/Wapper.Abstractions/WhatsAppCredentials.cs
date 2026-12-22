using System.Text;

namespace Wapper;

/// <summary>
/// The credentials one tenant sends to the Cloud API.
/// </summary>
/// <remarks>
/// <see cref="object.ToString"/> deliberately leaves the access token and the app secret out.
/// A record prints every property by default, so logging one — or an object holding one —
/// would put a working secret into the log.
/// </remarks>
public sealed record WhatsAppCredentials
{
    /// <summary>System user or business access token presented as a bearer token.</summary>
    public required string AccessToken { get; init; }

    /// <summary>Identifier of the business phone number that sends and receives messages.</summary>
    public required string PhoneNumberId { get; init; }

    /// <summary>
    /// Identifier of the WhatsApp Business Account the phone number belongs to. Only the
    /// management endpoints (templates, subscribed apps, phone numbers) need it, so it is
    /// optional for an application that merely sends messages.
    /// </summary>
    public string? WhatsAppBusinessAccountId { get; init; }

    /// <summary>
    /// The Messaging account that pays for what this tenant sends. Goes with every message
    /// sent through <c>/messages</c> when set, and changes nothing when not.
    /// </summary>
    /// <remarks>
    /// Needed only when the access token reaches several Messaging accounts on this phone
    /// number: without it Meta may bill the wrong one or refuse the message. The id is the
    /// one Meta used to call the WhatsApp Business Account's. It is a setting of its own, and
    /// not taken from <see cref="WhatsAppBusinessAccountId"/>, so that a wrong id there does
    /// not start refusing messages that used to go out.
    /// </remarks>
    public string? MessagingAccountId { get; init; }

    /// <summary>
    /// Identifier of the Meta app the token belongs to. It addresses the resumable upload
    /// endpoint — which is how a business profile picture is set — and keys the app-level
    /// rate limit, so several tenants sharing one app share one budget. Optional: without it
    /// the app budget falls back to being keyed per tenant.
    /// </summary>
    public string? AppId { get; init; }

    /// <summary>
    /// Secret of the Meta app, which signs the webhook deliveries for this tenant. Read by the
    /// webhook endpoint when <c>WhatsAppOptions.AppSecret</c> is not configured for the
    /// tenant — which is how a host keeping its tenants in a database, on separate Meta apps,
    /// supplies a secret per app. Never printed.
    /// </summary>
    public string? AppSecret { get; init; }

    /// <summary>Prints everything except the access token and the app secret.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AccessToken = ***, PhoneNumberId = ").Append(PhoneNumberId);

        if (WhatsAppBusinessAccountId is { } account)
        {
            builder.Append(", WhatsAppBusinessAccountId = ").Append(account);
        }

        if (MessagingAccountId is { } messagingAccount)
        {
            builder.Append(", MessagingAccountId = ").Append(messagingAccount);
        }

        if (AppId is { } app)
        {
            builder.Append(", AppId = ").Append(app);
        }

        return true;
    }
}
