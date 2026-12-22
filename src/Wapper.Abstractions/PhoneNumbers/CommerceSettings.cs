namespace Wapper.PhoneNumbers;

/// <summary>What a customer can do with the catalog in a number's chat.</summary>
public sealed record CommerceSettings
{
    /// <summary>
    /// Whether products can be put in a cart and ordered. On unless it was turned off.
    /// </summary>
    public bool CartEnabled { get; init; }

    /// <summary>
    /// Whether the catalog shows in the chat and the business profile. Off unless it was
    /// turned on.
    /// </summary>
    public bool CatalogVisible { get; init; }
}