using Wapper.Templates;

namespace Wapper.Accounts;

/// <summary>Where a business account stands with onboarding to the Marketing Messages API.</summary>
public enum MarketingMessagesOnboardingStatus
{
    /// <summary>Something the platform returned that this library does not recognise.</summary>
    Unknown,

    /// <summary>Eligible, and waiting for the business to accept the terms.</summary>
    Eligible,

    /// <summary>Onboarded: marketing templates go out through the Marketing Messages API.</summary>
    Onboarded,

    /// <summary>The account needs a valid payment method first.</summary>
    PendingValidPaymentMethod,

    /// <summary>Meta is finishing the set-up, which it says takes under ten minutes.</summary>
    PendingInternalSetup,

    /// <summary>The account uses the on-behalf-of ownership model, which is not supported.</summary>
    IneligibleOnBehalfOfWaba,

    /// <summary>The account is inactive or restricted from messaging.</summary>
    IneligibleInactiveOrRestricted,

    /// <summary>The account is in a region the Marketing Messages API does not serve.</summary>
    IneligibleCountryNotSupported,

    /// <summary>The number is in use on the WhatsApp Business app.</summary>
    IneligibleUsingWhatsAppBusinessApp,
}

/// <summary>A business account's Marketing Messages API settings.</summary>
public sealed record MarketingMessagesSettings
{
    /// <summary>How far onboarding has got.</summary>
    public MarketingMessagesOnboardingStatus OnboardingStatus { get; init; }

    /// <summary>The raw status string, in case Meta sent one this library does not know.</summary>
    public string? RawOnboardingStatus { get; init; }

    /// <summary>
    /// Whether marketing templates are refused on the Cloud API's <c>/messages</c>, with
    /// <see cref="WhatsAppErrorCodes.MarketingTemplatesDisabledOnCloudApi"/>. Null when Meta
    /// did not say.
    /// </summary>
    public bool? MarketingDisabledOnCloudApi { get; init; }

    /// <summary>
    /// The account-wide automatic creative optimizations. Empty when Meta reported none.
    /// </summary>
    public CreativeFeatureSet CreativeFeatures { get; init; } = CreativeFeatureSet.Empty;
}
