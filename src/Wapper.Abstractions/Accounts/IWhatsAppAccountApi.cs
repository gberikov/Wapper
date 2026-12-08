using Wapper.Templates;

namespace Wapper.Accounts;

/// <summary>A Meta app receiving a WhatsApp Business Account's webhooks.</summary>
public sealed record SubscribedApp
{
    /// <summary>Identifier of the app.</summary>
    public string? Id { get; init; }

    /// <summary>Its name, as it appears in the app dashboard.</summary>
    public string? Name { get; init; }

    /// <summary>Where to find it.</summary>
    public string? Link { get; init; }
}

/// <summary>
/// The WhatsApp Business Account itself, rather than one of the things it holds.
/// </summary>
/// <remarks>
/// <para>
/// Every call here needs <see cref="WhatsAppCredentials.WhatsAppBusinessAccountId"/> and
/// spends the account's hourly management allowance, which the client paces for you.
/// </para>
/// <para>
/// Subscribing is the step that is easy to forget and impossible to debug: a webhook endpoint
/// can be configured, reachable and correctly signed, and still receive nothing at all until
/// the app is subscribed to the account. A host onboarding tenants through Embedded Signup
/// has to do this for each one.
/// </para>
/// </remarks>
public interface IWhatsAppAccountApi
{
    /// <summary>Lists the apps receiving this account's webhooks.</summary>
    Task<IReadOnlyList<SubscribedApp>> GetSubscribedAppsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Subscribes the app the access token belongs to, so its webhooks start arriving.
    /// </summary>
    /// <remarks>
    /// There is nothing to pass: Meta subscribes whichever app the token belongs to. Calling
    /// it again when already subscribed is harmless.
    /// </remarks>
    Task SubscribeAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops this account's webhooks reaching the app.</summary>
    Task UnsubscribeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the account's Marketing Messages API onboarding status, whether marketing
    /// templates are switched off on the Cloud API, and its creative optimizations.
    /// </summary>
    Task<MarketingMessagesSettings> GetMarketingMessagesSettingsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Switches marketing templates off on the Cloud API's <c>/messages</c>, or back on.
    /// </summary>
    /// <param name="disabled">
    /// True to refuse marketing templates on <c>/messages</c> with
    /// <see cref="WhatsAppErrorCodes.MarketingTemplatesDisabledOnCloudApi"/>; false restores
    /// Meta's default.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Only set it once <see cref="MarketingMessagesSettings.OnboardingStatus"/> is
    /// <see cref="MarketingMessagesOnboardingStatus.Onboarded"/>. Before that, a send through
    /// the Marketing Messages API that would have fallen back to the Cloud API is refused with
    /// the same error instead. Once set, a template whose category moved to marketing fails
    /// loudly on <c>/messages</c> rather than quietly going out the old way — which is what
    /// Meta's routing guidance relies on.
    /// </remarks>
    Task SetMarketingDisabledOnCloudApiAsync(
        bool disabled,
        CancellationToken cancellationToken = default);

    /// <summary>Sets the account-wide automatic creative optimizations.</summary>
    /// <param name="features">
    /// The optimizations to set — <see cref="CreativeFeatureSet.OptOutAll"/> to switch off
    /// every one known. Keys left out keep their value at Meta.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// Meta does not document whether the account or the template setting wins when they
    /// disagree. An application that wants a template to look exactly as written sets both.
    /// </remarks>
    Task SetCreativeFeaturesAsync(
        CreativeFeatureSet features,
        CancellationToken cancellationToken = default);
}
