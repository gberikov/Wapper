namespace Wapper.PhoneNumbers;

/// <summary>How Meta should deliver a verification code to a business phone number.</summary>
public enum VerificationCodeMethod
{
    /// <summary>A text message.</summary>
    Sms,

    /// <summary>A voice call reading the code out.</summary>
    Voice,
}

/// <summary>
/// The callback URLs that apply to a phone number. Meta sends its messages and statuses to the
/// first of the three that is set.
/// </summary>
public sealed record WebhookCallbacks
{
    /// <summary>The number's own, when it has one.</summary>
    public Uri? PhoneNumber { get; init; }

    /// <summary>The account's, when it has one.</summary>
    public Uri? BusinessAccount { get; init; }

    /// <summary>The one set on the Meta app.</summary>
    public Uri? Application { get; init; }
}

/// <summary>
/// Reading the business phone numbers of a WhatsApp Business Account, and getting one onto
/// the Cloud API.
/// </summary>
/// <remarks>
/// <para>
/// These calls are billed against the account's management allowance — 200 requests an hour,
/// or 5000 once the account has a registered phone number — which the client paces for you.
/// </para>
/// <para>
/// A number cannot be created or deleted through the API. Numbers are added in WhatsApp
/// Manager, Meta Business Suite or Embedded Signup, and only a business portfolio admin can
/// remove one.
/// </para>
/// </remarks>
public interface IPhoneNumbersApi
{
    /// <summary>
    /// Lists the numbers on the account, newest onboarding first, fetching further pages as
    /// they are read.
    /// </summary>
    /// <remarks>
    /// Needs <see cref="WhatsAppCredentials.WhatsAppBusinessAccountId"/>. An application that
    /// only sends messages never has to configure it; one that inspects its numbers does.
    /// </remarks>
    IAsyncEnumerable<PhoneNumber> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads one number.</summary>
    /// <param name="phoneNumberId">
    /// Which number. Defaults to the tenant's own, so a single-number application can call
    /// this with no arguments.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Worth calling at startup: <see cref="PhoneNumber.Status"/> says whether the number can
    /// send at all, and <see cref="PhoneNumber.Throughput"/> says how fast.
    /// </remarks>
    Task<PhoneNumber> GetAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks whether the number can send, and what is in the way if it cannot.
    /// </summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Covers the number, the WhatsApp Business Account, the business portfolio and the Meta
    /// app, any of which can be the reason, with Meta's own explanation for each.
    /// </remarks>
    Task<MessagingHealth> GetHealthAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the two-step verification PIN.
    /// </summary>
    /// <param name="pin">Six digits.</param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// The PIN is required to register the number and to delete it, and this is the only way
    /// to set a new one without knowing the old one. Two-step verification cannot be switched
    /// off through the API. Meta is retiring the PIN for eligible numbers, which then have none
    /// to set.
    /// </remarks>
    Task SetTwoStepPinAsync(
        string pin,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks Meta to send a verification code to the number.
    /// </summary>
    /// <param name="method">Whether to text the code or read it out in a call.</param>
    /// <param name="language">
    /// Locale of the message carrying the code. Meta's reference calls this a two-letter
    /// language code and then gives <c>en_US</c> in every example; both are accepted.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// <para>
    /// This is step one of getting a number onto the Cloud API: request a code, pass it to
    /// <see cref="VerifyAsync"/>, then <see cref="RegisterAsync"/>. The number must already
    /// have been added to the account in WhatsApp Manager.
    /// </para>
    /// <para>
    /// Check <see cref="PhoneNumber.CodeVerification"/> first: asking for a code for a number
    /// that is already verified fails with code <c>136024</c>.
    /// </para>
    /// <para>
    /// The call is never retried automatically, because a retry sends a second code and only
    /// the newest one works — leaving whoever is reading the first message stuck.
    /// </para>
    /// </remarks>
    Task RequestVerificationCodeAsync(
        VerificationCodeMethod method,
        string language = "en_US",
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies ownership of the number with the code that was sent to it.
    /// </summary>
    /// <param name="code">
    /// The code from the message. Meta writes it with a hyphen and expects it without one, so
    /// hyphens and spaces are stripped here.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task VerifyAsync(
        string code,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Registers the verified number for use with the Cloud API.
    /// </summary>
    /// <param name="pin">
    /// The number's six-digit two-step verification PIN. If it has none yet, this sets it.
    /// Meta is retiring the PIN for eligible numbers and still requires six digits here.
    /// </param>
    /// <param name="dataLocalizationRegion">
    /// Two-letter ISO 3166 country code to keep data at rest in — <c>DE</c>, <c>IN</c>,
    /// <c>BR</c> and the other regions Meta lists. Leave it out for no local storage.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// <para>
    /// A number can only be registered through the API — WhatsApp Manager cannot do it. Also
    /// call this again after a display name change is approved, which the
    /// <c>phone_number_name_update</c> webhook announces.
    /// </para>
    /// <para>
    /// Registration and deregistration share an allowance of ten attempts per number per 72
    /// hours; the eleventh fails with code <c>133016</c> and locks the number out for the rest
    /// of the window. Because of that this call is never retried automatically, and
    /// <c>133016</c> is never retried at all.
    /// </para>
    /// <para>
    /// Local storage cannot be turned off or moved in place: deregister the number and
    /// register it again, with a different region or with none.
    /// </para>
    /// </remarks>
    Task RegisterAsync(
        string pin,
        string? dataLocalizationRegion = null,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the number off the Cloud API, and disables local storage on it.
    /// </summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Neither the number nor its message history is deleted; it simply stops working until it
    /// is registered again. Spends the same ten-attempts-per-72-hours allowance as
    /// <see cref="RegisterAsync"/>, so it is not retried automatically either.
    /// </remarks>
    Task DeregisterAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the public key Meta encrypts Flow endpoint traffic with.
    /// </summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The key, or <see langword="null"/> when none has been uploaded.</returns>
    Task<BusinessEncryptionKey?> GetEncryptionKeyAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Uploads the public key Meta should encrypt Flow endpoint traffic with.
    /// </summary>
    /// <param name="publicKey">
    /// A 2048-bit RSA public key in PEM form, newlines and all.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Required before a Flow with an endpoint will run: Meta encrypts every request to that
    /// endpoint with this key, and refuses to send the Flow at all until there is one.
    /// </remarks>
    Task SetEncryptionKeyAsync(
        string publicKey,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads whether the number has a cart and shows its catalog.</summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<CommerceSettings> GetCommerceSettingsAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Turns the number's cart, or the display of its catalog, on or off.</summary>
    /// <param name="cartEnabled">
    /// Whether products can be put in a cart and ordered. Unchanged when left out.
    /// </param>
    /// <param name="catalogVisible">
    /// Whether the catalog shows in the chat and the business profile. Unchanged when left out.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">Neither setting is given.</exception>
    /// <remarks>
    /// Hiding the catalog also breaks the links to it that customers already have, and the
    /// button that opens it: both answer with a warning that the link is invalid.
    /// </remarks>
    Task UpdateCommerceSettingsAsync(
        bool? cartEnabled = null,
        bool? catalogVisible = null,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads where the number's webhooks go.</summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<WebhookCallbacks> GetWebhookCallbacksAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the number's webhooks to a callback URL of its own, ahead of the account's and
    /// the app's.
    /// </summary>
    /// <param name="callbackUrl">An <c>https</c> address of at most 200 characters.</param>
    /// <param name="verifyToken">
    /// What the endpoint there expects in the subscription handshake, which for this library's
    /// is <c>WhatsAppOptions.WebhookVerifyToken</c>.
    /// </param>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Meta checks the address with that handshake while the call runs, so the endpoint has to
    /// be up already. The app still has to be subscribed to the account, and template and
    /// account events still go to the app's own URL.
    /// </remarks>
    Task SetWebhookOverrideAsync(
        Uri callbackUrl,
        string verifyToken,
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the number's own callback URL, so its webhooks go to the account's, or to the
    /// app's when the account has none.
    /// </summary>
    /// <param name="phoneNumberId">Which number. Defaults to the tenant's own.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task RemoveWebhookOverrideAsync(
        string? phoneNumberId = null,
        CancellationToken cancellationToken = default);
}
