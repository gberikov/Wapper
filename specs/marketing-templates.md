# Spec: carousel, limited-time offer and product templates

Status: agreed. Branch: `feature/marketing-templates` off `develop`. Target release: 0.11.0.

## Why

Products and carousels can be sent since 0.10.0, but only inside the 24-hour window. Outside it a
business needs a template, and these are the ones the library cannot create, read or fill:

| Template | What is missing |
|---|---|
| Media card carousel | the `CAROUSEL` component |
| Product card carousel | the same, with a product header and an `SPM` button |
| Limited-time offer | the `LIMITED_TIME_OFFER` component |
| Single product | the product header and the `SPM` button |
| Several products | the `MPM` button |
| Whole catalog | the `CATALOG` button |

## Sources

Checked on 2026-12-22. Paths are under
`developers.facebook.com/documentation/business-messaging/whatsapp/`.

- `templates/marketing-templates/media-card-carousel-templates`
- `catalogs/product-card-carousel-template-messages`
- `templates/marketing-templates/limited-time-offer-templates`
- `catalogs/spm-template-messages`
- `catalogs/mpm-template-messages`
- `catalogs/catalog-template-messages`
- `templates/components`

## Out of scope

- GIF headers. Meta accepts them only through the Marketing Messages API. Section 5 keeps such a
  template from losing its header.
- Call permission requests.
- `Placeholders()` and `QuickReplyIndexes()` for a card. They keep describing the template itself.
- Text lengths and button counts on create. See the decision in section 4.

## 1. Defining a template

`Template` gains two properties. Everything else reuses the existing header, body and buttons.

```csharp
public sealed record Template
{
    // ...
    public TemplateLimitedTimeOffer? LimitedTimeOffer { get; init; }
    public IReadOnlyList<TemplateCard> Cards { get; init; } = [];
}

public sealed record TemplateLimitedTimeOffer
{
    public required string Text { get; init; }
    public bool? HasExpiration { get; init; }
}

public sealed record TemplateCard
{
    public required TemplateHeader Header { get; init; }
    public TemplateBody? Body { get; init; }
    public IReadOnlyList<TemplateButton> Buttons { get; init; } = [];
}
```

New factories, each with its enum value:

| Factory | Enum value | On the wire |
|---|---|---|
| `TemplateHeader.FromProduct()` | `TemplateHeaderFormat.Product` | `"format": "PRODUCT"` |
| `TemplateButton.Product(text = "View")` | `TemplateButtonKind.Product` | `SPM` |
| `TemplateButton.ProductList(text = "View items")` | `TemplateButtonKind.ProductList` | `MPM` |
| `TemplateButton.Catalog(text = "View catalog")` | `TemplateButtonKind.Catalog` | `CATALOG` |

The defaults are the labels in Meta's examples. Meta calls the first two buttons
"non-customizable", but a template in another language may need another label, so it stays a
parameter.

On the wire the offer goes between the header and the body, as in Meta's example, and the
carousel goes last. The samples in a card follow the template's `ParameterFormat`.

## 2. Sending

### Decision: a card is filled with the same components as a template

```csharp
await whatsApp.Messages.SendTemplateAsync(customer, new TemplateMessage
{
    Name = "carousel_template_media_cards_v1",
    Language = "en_US",
    Components =
    [
        TemplateComponent.Body(TemplateParameter.FromText("Pablo")),
        TemplateComponent.Carousel(
            new TemplateCardValues(
                TemplateComponent.Header(TemplateParameter.FromImage(photo1)),
                TemplateComponent.QuickReplyButton(0, "more-aloes"),
                TemplateComponent.UrlButton(1, "blue-elf")),
            new TemplateCardValues(
                TemplateComponent.Header(TemplateParameter.FromImage(photo2)),
                TemplateComponent.QuickReplyButton(0, "more-crassulas"),
                TemplateComponent.UrlButton(1, "buddha"))),
    ],
});
```

`TemplateCardValues` holds a list of `TemplateComponent`. `card_index` is the position in the
list; the caller never sets it.

New members:

```csharp
// TemplateComponent
public IReadOnlyList<TemplateCardValues> Cards { get; init; } = [];
public static TemplateComponent Carousel(params IReadOnlyList<TemplateCardValues> cards);
public static TemplateComponent LimitedTimeOffer(DateTimeOffset expiresAt);
public static TemplateComponent CatalogButton(int index, string? thumbnailProductId = null);
public static TemplateComponent ProductListButton(
    int index, string thumbnailProductId, IReadOnlyList<ProductSection> sections);

// TemplateParameter
public static TemplateParameter FromProduct(string catalogId, string productId);
```

`TemplateComponentType` gains `Carousel` and `LimitedTimeOffer`. `ProductSection` is the type
from 0.10.0.

### On the wire

- `card_index` is a number, while a button's `index` stays a string as today.
- The expiry is `expiration_time_ms`: Unix time in milliseconds, as a number.
- `sub_type` is `CATALOG` in upper case and `mpm` in lower case, as in Meta's examples.
- Without a thumbnail `CatalogButton` sends no `parameters`, and Meta shows the first product of
  the catalog.
- An `SPM` button is never sent: its product is in the header.
- A Flow button, a catalog button and a product list button all send a parameter of type
  `action`. `Validate` has to look at what is inside, not only at the type.

### Checked before sending

- A carousel has 1 to 10 cards, and a card holds only header, body and button components. A
  carousel inside a card is refused.
- Ids are not blank.
- A product list follows the rules `SendProductListAsync` already has, in the same code, plus at
  most 10 sections, which Meta does document for templates.

## 3. `Validate`

`Template.Validate(message)` covers the new parts, so a broadcast is checked before its first
message:

- Each card is checked like a small template: header, body placeholders, buttons.
- **Media cards:** as many as the template defines, no more and no fewer.
- **Product cards:** 2 to 10, whatever the template defines. Meta says to define two and send up to
  ten. A card past the defined ones is checked against the last of them.
- A product header needs a `product` value.
- A product list button needs its component; a catalog button does not.
- An offer with `HasExpiration = true` needs its expiry.
- A carousel or an offer the template does not have is `Unexpected`, unless the template lists
  that component under `UnknownComponents`. Then nothing can be said about it.

`TemplateIssue` gains `int? Card`, counted from zero, and the description names the card.

## 4. Checks on create and update

### Decision: the structure, not the lengths

The library does not check text lengths in templates today; Meta does. That stays, so a changed
limit at Meta needs no new version. What is checked is what makes the new kinds what they are.
Each failure is an `ArgumentException` that names the problem:

- **Carousel:** 2 to 10 cards; an image, video or product header on each; all cards with the same
  header format, the same presence of a body and the same button kinds in the same order. Beside
  the cards there is only a body.
- **Limited-time offer:** no footer, no carousel, and a header that is an image, a video or absent.
- **All of the new kinds:** the category is `Marketing`.

Meta's page says a card has "up to two buttons" while its own syntax shows three. The number is
not checked.

`UpdateAsync` runs the same checks except the category, which an edit never sends.

## 5. Reading

- `CAROUSEL` and `LIMITED_TIME_OFFER` become typed and leave `UnknownComponents`.
- A carousel with anything in a card the library does not know, down to a single field, stays **whole** in
  `UnknownComponents` and `UnknownComponentsJson`, and `Cards` is empty. So an edit is refused, as
  it is today, and cannot erase the part that was not understood.
- The same goes for an offer that is not exactly a text and an optional `has_expiration`.
- **Fix:** a header of an unknown format, such as `GIF`, is dropped without a trace today, and
  `UpdateAsync` would then write the template back without it. It goes to `UnknownComponents` too.
- **Fix:** `example.body_text` is read as a list of lists only. Meta's pages also show a bare
  string and a flat list. All three are read, because one unusual template must not fail a whole
  listing.

## Compatibility

No interface changes, and existing calls compile and behave as before. Two things differ for code
that worked around the gap:

- `UnknownComponents` no longer lists carousels and offers.
- Catalog and product buttons have a `Kind` of their own instead of `Unknown`. A `switch` over the
  extended enums may need new cases.

## Tests

- Create: the JSON of each of the six templates against Meta's example.
- Read: the same six back; create, read and update leave the components as they were.
- Send: the JSON of each of the six against Meta's example; a catalog button with and without a
  thumbnail; a send through the marketing endpoint, to show it shares the common path.
- Each structural check, at its limit and one past it.
- `Validate`: too few and too many media cards, three product cards for a template with two, a wrong
  value in the second card, a missing expiry, a Flow value for a catalog button.
- An unknown button in a card keeps the carousel whole and refuses the update. A `GIF` header does
  the same.
- `body_text` in its three shapes.
- The AOT smoke test creates, reads and sends a carousel template.

## Documentation

`docs/templates.md` (the new kinds, instead of "What cannot be modelled yet"), `docs/sending.md`
(a link from products and carousels), `docs/coverage.md` and `docs/raw.md` (no longer missing),
`CHANGELOG.md`.

What the docs must say:

- A media carousel is sent with exactly as many cards as it was approved with; a product carousel
  with 2 to 10.
- Give each card's quick reply its own payload. Without one the reply carries only the label, which
  is the same on every card, so the card cannot be told apart.
- A tap on a quick reply of a template arrives as the existing `TemplateButtonReply`, with
  the payload.
- WhatsApp Web and desktop show an offer without its timer, and the copy-code button disappears
  after the expiry.
- Put the copy-code button of an offer first, before the link.

## Unconfirmed

Meta's documentation leaves these open, and nothing here has run against a live account:

1. Whether a sample handle read back from a template can be sent again on an edit. If not, editing
   a carousel needs a fresh upload for every card. The same question already stands for an ordinary
   media header.
2. Whether an expiry is needed when `HasExpiration` is false. Meta's table calls it required
   without conditions. `Validate` does not ask for it then.
3. Whether the component of a catalog button may be left out completely. The page only says that
   `parameters` may.
4. Whether a product carousel with a URL button needs anything beyond the ordinary `url` component.
