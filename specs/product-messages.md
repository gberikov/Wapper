# Spec: product messages, carousels without a template, commerce settings

Status: agreed. Branch: `feature/product-messages` off `develop`. Target release: 0.10.0.

## Why

An order placed from a catalog already arrives typed, as `OrderMessage`, and so does the product
a customer asks about. The other direction is missing: showing a customer the products takes a
hand-written `Raw` call, and so does turning the cart on.

The interactive carousel is in the same release because the product carousel is one of its two
forms, and both go out through the same payload.

## Sources

Checked on 2026-12-22. Paths are under
`developers.facebook.com/documentation/business-messaging/whatsapp/`.

- Single product: `catalogs/single-product-messages`
- Several products: `catalogs/multi-product-messages`
- Whole catalog: `catalogs/catalog-messages`
- Product carousel: `catalogs/interactive-product-carousel-messages`
- Media carousel: `messages/interactive-media-carousel-messages`
- Commerce settings: `catalogs/sell-products-and-services/set-commerce-settings` and
  `reference/whatsapp-business-phone-number/phone-number-api`
- Section title and header rules: `reference/whatsapp-business-phone-number/message-api`

## Out of scope

- Product, catalog and carousel **templates**. They need nested components and are the next
  release.
- Managing the catalog: creating one, uploading products, connecting it to an account. That is
  Commerce Manager and the Marketing API. `Raw` reaches it.
- Catalog links (`wa.me/c/...`). They are a text message.
- Checkout buttons and payments. India only, and a product of their own.

## 1. Product messages

Three methods on `IMessagesApi`, shaped like the interactive ones already there: `to`, the
message, `replyToMessageId`, `callbackData`, `cancellationToken`.

| Method | Message | Meta's `type` |
|---|---|---|
| `SendProductAsync` | `ProductMessage` | `product` |
| `SendProductListAsync` | `ProductListMessage` | `product_list` |
| `SendCatalogAsync` | `CatalogMessage` | `catalog_message` |

```csharp
public sealed record ProductMessage
{
    public required string CatalogId { get; init; }
    public required string ProductId { get; init; }
    public string? Body { get; init; }
    public string? Footer { get; init; }
}

public sealed record ProductListMessage
{
    public required string CatalogId { get; init; }
    public required string Header { get; init; }
    public required string Body { get; init; }
    public required IReadOnlyList<ProductSection> Sections { get; init; }
    public string? Footer { get; init; }
}

public sealed record ProductSection
{
    public string? Title { get; init; }
    public required IReadOnlyList<string> ProductIds { get; init; }
}

public sealed record CatalogMessage
{
    public required string Body { get; init; }
    public string? ThumbnailProductId { get; init; }
    public string? Footer { get; init; }
}
```

### Decision: the catalog id is part of the message

Not a setting beside `PhoneNumberId`. A setting left empty would only show when a message is
sent, and every credentials provider would have to carry a field most tenants never use. A
`CatalogMessage` has none: Meta opens the catalog connected to the account.

### `ProductId`

It is Meta's `product_retailer_id`: the seller's own SKU, shown as Content ID in Commerce
Manager, and not an id Meta made up. The XML docs say so. It is the same value `OrderMessage`
and `ReferredProduct` bring back as `ProductRetailerId`.

### Checked before sending

- Ids, `Body` where it is required, and the list's `Header` are not blank.
- A list has at least one section, no section is empty, and there are 1 to 30 products in all.
- Every section has a title once there is more than one; a title has at most 24 characters.
- A header and a footer have at most 60 characters, as in the other interactive messages.
- A catalog message's body has at most 1024 characters.

Meta's pages give no body limit for `product` and `product_list`, and no limit on the number of
sections. Neither is checked; a wrong guess would refuse a message Meta accepts.

### What the docs must say

- When no product matches the catalog, the send fails with `131009`. When only some match, the
  message goes out **without the others**, and Meta reports it separately. A successful send is
  not proof that the customer sees every product.
- `131009` right after connecting a catalog may only mean it has not synced yet. Developers
  report minutes to an hour; Meta's error page says to retry after ten minutes.
- These messages need an open 24-hour window, like any message without a template.

## 2. Carousels

### Decision: two methods

`SendCarouselAsync` for media cards and `SendProductCarouselAsync` for products. Meta uses one
`carousel` type for both but does not document mixing them, and a product carousel must stay
within one catalog. With two types neither mistake can be written.

```csharp
public sealed record CarouselMessage
{
    public required string Body { get; init; }
    public required IReadOnlyList<CarouselCard> Cards { get; init; }
}

public sealed record CarouselCard
{
    public required InteractiveHeader Header { get; init; }
    public string? Body { get; init; }

    // One of the two: a link button, or quick replies.
    public string? ButtonText { get; init; }
    public Uri? Url { get; init; }
    public IReadOnlyList<ReplyButton>? Buttons { get; init; }
}

public sealed record ProductCarouselMessage
{
    public required string Body { get; init; }
    public required string CatalogId { get; init; }
    public required IReadOnlyList<string> ProductIds { get; init; }
}
```

`InteractiveHeader` and `ReplyButton` are the existing types. `card_index` is the position in
the list; the caller never sets it.

### On the wire

- A media card's `type` is `cta_url`, also when it has quick replies. That is how Meta's own
  example reads.
- A quick reply here is `{"type": "quick_reply", "quick_reply": {...}}`, unlike the
  `{"type": "reply", "reply": {...}}` of a button message.
- A product card is `type: "product"` with `product_retailer_id` and `catalog_id` in `action`.

### Checked before sending

- 2 to 10 cards or products; a body of 1 to 1024 characters.
- A card's header is an image or a video.
- A card has either `Url` with `ButtonText`, or at least one quick reply, never both.
- All cards have the same kind of button and the same number of them.
- Card body: at most 160 characters and two line breaks. Button text: 20. Quick reply id: 256.

Meta says "one or more" quick replies and gives no maximum, so none is checked.

## 3. Commerce settings

Two methods on `IPhoneNumbersApi`, because the settings belong to a number:

```csharp
Task<CommerceSettings> GetCommerceSettingsAsync(
    string? phoneNumberId = null, CancellationToken cancellationToken = default);

Task UpdateCommerceSettingsAsync(
    bool? cartEnabled = null,
    bool? catalogVisible = null,
    string? phoneNumberId = null,
    CancellationToken cancellationToken = default);

public sealed record CommerceSettings
{
    public bool CartEnabled { get; init; }
    public bool CatalogVisible { get; init; }
}
```

- `GET` and `POST /{phone-number-id}/whatsapp_commerce_settings`. The values go in the **query**,
  the only place Meta documents, as `is_cart_enabled` and `is_catalog_visible`.
- A value left out is not sent, so it does not change. With both left out the call throws
  `ArgumentException` instead of sending an empty request.
- An empty `data` reads as Meta's defaults: cart on, catalog hidden. The same goes for a field
  missing from the answer.
- Both calls spend the management budget and need `whatsapp_business_management`.
- The docs warn that hiding the catalog breaks links to it and the **View catalog** button.

## Compatibility

No change for a caller. **Breaking** for an implementer: `IMessagesApi` gets five more methods and
`IPhoneNumbersApi` two.

## Tests

- The exact JSON of each message against Meta's example, and with every optional field left out.
- Each check above, at its limit and one past it.
- A media carousel with links and one with quick replies; cards that differ are refused.
- Commerce settings: the query with one value and with both, neither refused, another number's
  id, an empty `data`.
- One send to a business-scoped user id, to show the new methods share the common path.
- The AOT smoke test in CI sends a carousel, the deepest of the new payloads, and reads the
  commerce settings.

## Documentation

`docs/sending.md` (products and carousels), `docs/phone-numbers.md` (commerce settings),
`docs/coverage.md` and `docs/raw.md` (no longer missing), `CHANGELOG.md`.

## Unconfirmed

Meta's documentation leaves these open, and nothing here has run against a live account:

1. How a tap on a carousel's quick reply arrives. Expected as an ordinary `button_reply`, read as
   `InteractiveReply`; any other shape still arrives as `UnknownMessage`.
2. Whether a card's header accepts an uploaded media id. The page shows only `link`. Both are
   allowed, as in the other interactive headers.
3. Whether one `POST` may change both commerce settings. The reference lists both parameters, the
   guide shows one at a time.
4. Which webhook reports the products dropped from a list.
