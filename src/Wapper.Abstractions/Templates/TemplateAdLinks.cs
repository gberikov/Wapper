namespace Wapper.Templates;

/// <summary>
/// The Marketing API objects Meta links a marketing template to once the account is onboarded
/// to the Marketing Messages API.
/// </summary>
/// <remarks>
/// Meta creates a read-only ad account per business account and an ad, ad set and campaign per
/// marketing template. These ids are what the Marketing API's Insights endpoint takes to report
/// clicks and the conversions a Meta Pixel or the Conversions API recorded. Every one is null
/// on a template Meta has not linked: a non-marketing one, or one on an account that is not
/// onboarded.
/// </remarks>
public sealed record TemplateAdLinks
{
    /// <summary>The ad, <c>ad_id</c>.</summary>
    public string? AdId { get; init; }

    /// <summary>The ad set, <c>ad_adset_id</c>.</summary>
    public string? AdSetId { get; init; }

    /// <summary>The campaign, <c>ad_campaign_id</c>.</summary>
    public string? CampaignId { get; init; }

    /// <summary>The read-only ad account, <c>ad_account_id</c>.</summary>
    public string? AdAccountId { get; init; }
}
