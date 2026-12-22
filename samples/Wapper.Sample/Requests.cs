namespace Wapper.Sample;

/// <summary>
/// Recipients are phone numbers in international format, 15550001111, or business-scoped user
/// ids, US.13491208655302741918.
/// </summary>
internal sealed record SendText(string To, string Text);

internal sealed record SendOrderConfirmation(string To, string FirstName, string OrderNumber);

/// <summary>An approved marketing template with one named placeholder, <c>first_name</c>.</summary>
internal sealed record SendPromotion(string To, string Template, string Language, string FirstName, string CampaignId);

/// <summary>Up to three choices; a list message carries more.</summary>
internal sealed record SendChoice(string To, string Question, IReadOnlyList<string> Choices);

/// <summary>A file name in the sample's <c>outbox</c> folder; never a path.</summary>
internal sealed record SendDocument(string To, string FileName, string? Caption = null);
