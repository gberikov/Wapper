# Managing templates

A template is the only message allowed outside the 24-hour customer service window, and it
has to be approved before it can be sent.

```csharp
var created = await whatsApp.Templates.CreateAsync(new Template
{
    Name = "order_confirmation",
    Language = "en_US",
    Category = TemplateCategory.Utility,
    ParameterFormat = TemplateParameterFormat.Named,
    Body = new TemplateBody
    {
        Text = "Thank you, {{first_name}}! Your order number is {{order_number}}.",
        Examples =
        [
            new TemplateParameterExample("Pablo", "first_name"),
            new TemplateParameterExample("860198-230332", "order_number"),
        ],
    },
    Buttons = [TemplateButton.Link("Track order", "https://example.com/orders/{{1}}", "1234")],
}, cancellationToken: ct);
```

`created.Status` is `Pending`: review takes up to a day. The outcome arrives on the webhook,
so handle it rather than polling.

```csharp
builder.Services.AddWhatsAppWebhookHandler<TemplateWatcher, TemplateStatusChanged>();
```

On a rejection, `Reason` is a category — `InvalidFormat` — and says nothing about what to
change. `Details` and `Recommendation` carry the review's own words: *"Your template has
parameters placed next to each other"*, *"Separate parameters with descriptive text"*. Put
both in front of whoever has to fix the template.

A **marketing** template approved for the
[Marketing Messages API](sending.md#marketing-templates-and-the-marketing-messages-api) is
not usable there at once. Meta first synchronises it with the ad account it creates for the
business, which takes up to ten minutes; so does the first send after seven days unused.
Until then a send answers `134101` (`TemplateSyncing`). Wait rather than retrying in a loop.

Prefer named parameters over numbered ones. Numbered placeholders are matched by position, so
inserting one renumbers everything after it — in the template *and* in every call site that
sends it.

Whichever they are, check the values against the template before a broadcast goes out rather
than after: `template.Validate(message)` reports what is missing and what is extra, without a
call to Meta. See [Checking the values before the
wave](sending.md#checking-the-values-before-the-wave).

## What a template asks for

`Validate` answers whether a set of values fits. The other question — what the template wants
in the first place — is `Placeholders()`, and it is the list to put in front of a person:

```csharp
var template = await whatsApp.Templates.GetAsync(templateId, ct);

// named:    ["first_name", "conference_name"]
// numbered: ["{{1}}", "{{2}}"]
Console.WriteLine($"This template expects: {string.Join(", ", template.Placeholders())}");
```

Same counting rules as the check, and they are not the obvious ones: numbered placeholders are
counted by the **highest index**, so a body reading `only {{2}}` expects two values, and a
name repeated in a named template is one substitution. The order is fixed — ascending for
numbered ones, first appearance for named ones — so the list can be printed, stored, or
compared with yesterday's.

It reports the **body**, and only the body. A text header carries at most one placeholder and
so does each URL button, and each is numbered separately from the body: one flat list would
claim the header's `{{1}}` and the body's `{{1}}` were the same value. Read those from
`Header` and `Buttons`; `Validate` checks all of them together. An authentication template's
body has no placeholders — Meta writes that text itself — and still takes one value, the
passcode.

## Where a button sits

A payload goes to a button's **position among all the buttons**, whatever their kinds, so
`QuickReplyIndexes()` hands the positions over rather than leaving everyone to count them:

```csharp
foreach (var index in template.QuickReplyIndexes())
{
    components.Add(TemplateComponent.QuickReplyButton(index, payloads[index]));
}
```

For a template of nothing but quick replies the position and the payload's own ordinal agree,
which is exactly why counting by hand survives until the day someone adds a URL button between
them. After that the positions shift by one without a word: either every message of the wave
comes back with a bare `100`, or the payload lands on the neighbouring button and a customer
who tapped one thing is recorded as having tapped another.

Managing templates needs `WhatsAppBusinessAccountId` in configuration; sending messages does
not. These calls spend the account's management allowance (200 an hour, 5000 once a number is
registered), which the client paces separately from message throughput.

A template with an image, video or document header is reviewed against a sample, and the
sample goes up through a different endpoint than the media a message carries. It hands back a
*handle*, not a media id, and needs `WhatsApp:AppId`:

```csharp
await using var sample = File.OpenRead("hero.png");
var handle = await whatsApp.Templates.UploadHeaderSampleAsync(sample, "image/png", ct);

await whatsApp.Templates.CreateAsync(new Template
{
    Name = "seasonal_offer",
    Language = "en_US",
    Category = TemplateCategory.Marketing,
    Header = TemplateHeader.FromImage(handle),
    Body = new TemplateBody { Text = "Our summer range is in." },
}, cancellationToken: ct);
```

Reading a template back — `GetAsync`, or `ListAsync` — asks for every field, including the
quality score and the reason review turned it down, which Graph leaves out unless asked.

## One-time passcodes

An authentication template carries no text of its own — Meta writes the body and the footer in
every language it supports, which is the point of the category:

```csharp
await whatsApp.Templates.CreateAsync(
    Template.Authentication(
        "verification_code",
        "en_US",
        TemplateButton.AutofillOneTimePassword(
            [new TemplateApplication("com.example.app", "K2h6uSdG3xY")],
            autofillText: "Autofill"),
        codeExpirationMinutes: 10),
    cancellationToken: ct);
```

`AutofillOneTimePassword` fills the code straight into your Android app and falls back to
copying everywhere else, so it is always at least as good as `CopyOneTimePassword`. Get the
signature hash wrong and the code silently never arrives — Meta matches on it deliberately, so
a passcode cannot be autofilled into an impostor app.

## Buttons that open a Flow

A template is the only way to offer a [Flow](flows.md) outside the 24-hour window. The button
names a published Flow and the screen it opens on:

```csharp
await whatsApp.Templates.CreateAsync(new Template
{
    Name = "booking_reminder",
    Language = "en_US",
    Category = TemplateCategory.Marketing,
    Body = new TemplateBody { Text = "Your table is waiting. Pick a time." },
    Buttons = [TemplateButton.FlowById("Book a table", flowId, screen: "BOOK")],
}, cancellationToken: ct);
```

`FlowByName` takes the Flow's name instead; Meta stores the id behind it, so that is what reads
back. `FlowFromJson` creates the Flow together with the template. Prefer
`Flows.CreateAsync` followed by `FlowById`: it returns Meta's list of what is wrong with the
JSON. A Flow whose endpoint picks the first screen takes `FlowAction.DataExchange` and no
screen. Sending such a template is [in the Flows guide](flows.md#from-a-template).

## Carousels

A carousel is a body and 2 to 10 cards, each with a picture or a video, an optional text and
buttons of its own:

```csharp
TemplateCard Card(string handle, string slug) => new()
{
    Header = TemplateHeader.FromImage(handle),
    Buttons =
    [
        TemplateButton.QuickReply("More like this"),
        TemplateButton.Link("Shop", "https://shop.example/{{1}}", example: slug),
    ],
};

await whatsApp.Templates.CreateAsync(new Template
{
    Name = "new_plants",
    Language = "en_US",
    Category = TemplateCategory.Marketing,
    Body = new TemplateBody { Text = "New this week:" },
    Cards = [Card(elfHandle, "blue-elf"), Card(buddhaHandle, "buddha")],
}, cancellationToken: ct);
```

Each card is filled with the same components as a template, and button positions are counted
within the card:

```csharp
await whatsApp.Messages.SendTemplateAsync(customer, new TemplateMessage
{
    Name = "new_plants",
    Language = "en_US",
    Components =
    [
        TemplateComponent.Carousel(
            new TemplateCardValues(
                TemplateComponent.Header(TemplateParameter.FromImage(elfPhoto)),
                TemplateComponent.QuickReplyButton(0, "more:blue-elf"),
                TemplateComponent.UrlButton(1, "blue-elf")),
            new TemplateCardValues(
                TemplateComponent.Header(TemplateParameter.FromImage(buddhaPhoto)),
                TemplateComponent.QuickReplyButton(0, "more:buddha"),
                TemplateComponent.UrlButton(1, "buddha"))),
    ],
}, cancellationToken: ct);
```

- **Send exactly as many cards as the template was approved with.** Only a
  [carousel of products](#products-from-a-catalog) takes another number.
- **Give each quick reply its own payload.** The label is the same on every card, so without a
  payload there is no telling which card was tapped. The tap arrives as a `TemplateButtonReply`.
- Every card has the same parts: the same kind of header, a body on all or none, the same buttons
  in the same order. The library checks this before it sends the template to Meta. Text lengths
  it leaves to Meta: 160 characters for a card's body and 25 for a button.
- `Validate` checks each card too, and says which one in `TemplateIssue.Card`.

## Limited-time offers

An offer has a heading of up to 16 characters and, if you want one, a countdown:

```csharp
await whatsApp.Templates.CreateAsync(new Template
{
    Name = "summer_offer",
    Language = "en_US",
    Category = TemplateCategory.Marketing,
    LimitedTimeOffer = new TemplateLimitedTimeOffer { Text = "Expiring offer!", HasExpiration = true },
    Body = new TemplateBody { Text = "25% off everything until Sunday." },
    Buttons =
    [
        TemplateButton.CopyCode("SUMMER25"),
        TemplateButton.Link("Shop", "https://shop.example/summer"),
    ],
}, cancellationToken: ct);

await whatsApp.Messages.SendTemplateAsync(customer, new TemplateMessage
{
    Name = "summer_offer",
    Language = "en_US",
    Components =
    [
        TemplateComponent.LimitedTimeOffer(expiresAt),
        TemplateComponent.CopyCodeButton(0, "SUMMER25"),
    ],
}, cancellationToken: ct);
```

Put the copy-code button first; Meta expects the link after it. The code takes 15 characters here,
the body 600, the header is an image or a video, and there is no footer. After the offer ends the
copy-code button disappears. WhatsApp Web and desktop show the message without the countdown.

## Products from a catalog

The catalog has to be connected to the account. A product is named by your own SKU, as in
[product messages](sending.md#products-from-a-catalog); unlike those, a template can be sent
outside the 24-hour window.

| Shows | In the template | When sending |
|---|---|---|
| One product | `TemplateHeader.FromProduct()`, `TemplateButton.Product()` | `TemplateComponent.Header(TemplateParameter.FromProduct(catalogId, sku))` |
| Up to 30 products | `TemplateButton.ProductList()` | `TemplateComponent.ProductListButton(0, thumbnailSku, sections)` |
| The whole catalog | `TemplateButton.Catalog()` | `TemplateComponent.CatalogButton(0, thumbnailSku)`; without a SKU, the first product's picture |
| Products side by side | two `Cards` with a product header and `TemplateButton.Product()` | `TemplateComponent.Carousel(...)`, 2 to 10 cards with a product header each |

Define a carousel of products with two cards; the same template then takes up to ten:

```csharp
TemplateComponent.Carousel(
    [.. skus.Select(sku => new TemplateCardValues(
        TemplateComponent.Header(TemplateParameter.FromProduct(catalogId, sku))))])
```

## Components this library does not know

A template with a component, a header format or a part of a card that is new to this library still
reads back. Its type is listed under `Template.UnknownComponents` and its JSON under
`UnknownComponentsJson`. `UpdateAsync` refuses such a template rather than writing it back
without that part: components are replaced wholesale on an edit, so that write would erase it at
Meta. A GIF header is one example.

## Time to live

`Template.TimeToLive` is how long Meta keeps trying to deliver a message built from the
template before giving up on it, written as `message_send_ttl_seconds` on create and update
and read back the same way:

```csharp
await whatsApp.Templates.CreateAsync(
    template with { TimeToLive = TimeSpan.FromHours(12) },
    cancellationToken: ct);
```

A sale that ends tonight is the case for it: a message delivered tomorrow is worse than none.
Meta takes different ranges per category and checks them itself; this library sends the value
in whole seconds and leaves the range to Meta. For a **marketing** template the period only
takes effect on sends through the
[Marketing Messages API](sending.md#marketing-templates-and-the-marketing-messages-api) —
Meta offers it nowhere else for marketing. Unset, Meta's default for the category applies.

## Automatic creative optimizations

A marketing template sent through the [Marketing Messages API](sending.md#marketing-templates-and-the-marketing-messages-api)
does not always look the way it was written. Meta tests variations and keeps whichever earns
the most clicks. It may filter or retouch the header image, pull a headline or a tap-target
title out of the body, reformat the text, and append catalog products. More variations are
on the way: a promotion tag on the image, an image banner, a rewritten call to action,
hyperlinked phrases, a business profile card. Templates are opted in by default.

Each optimization is a key in `creative_features_spec`, opted in or out on a template or on
the whole account. `CreativeFeature` names fourteen keys: the ten Meta documents, and
`hyperlink_formatting`, `image_banner`, `image_end_card` and `dynamic_cta_text`, which Meta
already returns on live templates — opted in, on utility templates too — but has not yet
put in its reference. `CreativeFeatureSet` holds any key, including ones Meta adds later:

```csharp
// A new template that goes out exactly as written.
await whatsApp.Templates.CreateAsync(
    template with { CreativeFeatures = CreativeFeatureSet.OptOutAll() },
    cancellationToken: ct);

// An approved template: only the optimizations change, without a content edit or review.
await whatsApp.Templates.SetCreativeFeaturesAsync(templateId, CreativeFeatureSet.OptOutAll(), ct);

// Every template on the account.
await whatsApp.Account.SetCreativeFeaturesAsync(CreativeFeatureSet.OptOutAll(), ct);
```

`UpdateAsync` also sends `CreativeFeatures` when it is set. It replaces the components as
well, so it counts as a content edit: once a day and ten times in 30 days, and back through
review. Use `SetCreativeFeaturesAsync` to change the optimizations alone.

What a read returns:

- `Template.CreativeFeatures` is filled in by `GetAsync` and `ListAsync`, with keys lower-cased.
  It is null when Meta says nothing.
- `Account.GetMarketingMessagesSettingsAsync()` returns the account-wide set. Meta may not
  report it at all — an onboarded account read in December 2026 returned no
  `degrees_of_freedom_spec` — and then the set is empty. Empty means Meta said nothing, not
  that everything is off; the only way to know the account level is opted out is to write it.
- A write sends only the keys present, and Meta leaves the rest alone.
- A value Meta returns that this library does not recognise reads as `Unknown` and is never
  written back.

Three things are worth knowing:

- `OptOutAll()` covers the keys known when this package was built. A key Meta adds later is
  opted in by default on templates, so re-apply it after upgrading the package.
- Meta does not document whether the account or the template setting wins when they
  disagree. It also describes the account level as opted out by default and the template
  level as opted in. To be sure, set both.
- Optimizations apply only to sends through the Marketing Messages API, never to
  `SendTemplateAsync`. Meta returns the keys on utility templates too; they do nothing there.
- One change is not an optimization and cannot be switched off: Meta truncates the text of a
  message sent this way to three lines under a media header, four without one, and five when
  the body has a link and no button, behind a "Read more". Put what matters first.
