namespace Wapper.Messages;

/// <summary>
/// What the Marketing Messages API does with a message when the account has not finished
/// onboarding to it.
/// </summary>
public enum MarketingProductPolicy
{
    /// <summary>
    /// Send it through the Cloud API instead, billed as an ordinary marketing message. Meta's
    /// default when nothing is said.
    /// </summary>
    CloudApiFallback,

    /// <summary>Fail rather than fall back.</summary>
    Strict,
}
