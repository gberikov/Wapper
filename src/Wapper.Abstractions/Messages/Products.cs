namespace Wapper.Messages;

/// <summary>
/// A message that shows one product from a catalog.
/// </summary>
public sealed record ProductMessage
{
    /// <summary>The catalog the product is in. It has to be connected to the account.</summary>
    public required string CatalogId { get; init; }

    /// <summary>
    /// The product: your own SKU, which Commerce Manager calls the Content ID. An order brings
    /// it back as <c>ProductRetailerId</c>.
    /// </summary>
    public required string ProductId { get; init; }

    /// <summary>Optional text under the product.</summary>
    public string? Body { get; init; }

    /// <summary>Optional small print. Up to 60 characters.</summary>
    public string? Footer { get; init; }
}

/// <summary>A group of products under a heading.</summary>
public sealed record ProductSection
{
    /// <summary>
    /// The heading, up to 24 characters. Required once there is more than one section.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>The products, by the same id as <see cref="ProductMessage.ProductId"/>.</summary>
    public required IReadOnlyList<string> ProductIds { get; init; }
}

/// <summary>
/// A message that shows up to 30 products from a catalog, in sections.
/// </summary>
/// <remarks>
/// Products the catalog does not have are left out and the message still goes, so a successful
/// send does not mean the customer sees all of them. Only when none is found does it fail.
/// </remarks>
public sealed record ProductListMessage
{
    /// <summary>The catalog the products are in. It has to be connected to the account.</summary>
    public required string CatalogId { get; init; }

    /// <summary>The heading. Unlike in the other messages, required. Up to 60 characters.</summary>
    public required string Header { get; init; }

    /// <summary>The text under the heading.</summary>
    public required string Body { get; init; }

    /// <summary>The sections, holding 30 products between them at most.</summary>
    public required IReadOnlyList<ProductSection> Sections { get; init; }

    /// <summary>Optional small print. Up to 60 characters.</summary>
    public string? Footer { get; init; }
}

/// <summary>
/// A message with a button that opens the whole catalog connected to the account.
/// </summary>
public sealed record CatalogMessage
{
    /// <summary>The text above the button. Up to 1024 characters.</summary>
    public required string Body { get; init; }

    /// <summary>
    /// The product whose picture goes above the text, by the same id as
    /// <see cref="ProductMessage.ProductId"/>. The first in the catalog when left out.
    /// </summary>
    public string? ThumbnailProductId { get; init; }

    /// <summary>Optional small print. Up to 60 characters.</summary>
    public string? Footer { get; init; }
}

/// <summary>
/// A message with 2 to 10 products from one catalog, side by side.
/// </summary>
public sealed record ProductCarouselMessage
{
    /// <summary>The text above the products. Up to 1024 characters.</summary>
    public required string Body { get; init; }

    /// <summary>The catalog the products are in. It has to be connected to the account.</summary>
    public required string CatalogId { get; init; }

    /// <summary>
    /// The products, left to right, by the same id as <see cref="ProductMessage.ProductId"/>.
    /// </summary>
    public required IReadOnlyList<string> ProductIds { get; init; }
}