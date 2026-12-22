# Sending messages

## Sending a template message

The most common send, because it is the only one allowed once the 24-hour customer service
window has closed. The values go in by component, matched to the placeholders the template
declares:

```csharp
await whatsApp.Messages.SendTemplateAsync(
    customer,
    new TemplateMessage
    {
        Name = "order_confirmation",
        Language = "en_US",
        Components =
        [
            TemplateComponent.Body(
                TemplateParameter.FromText("Pablo", name: "first_name"),
                TemplateParameter.FromText("860198-230332", name: "order_number")),
            TemplateComponent.UrlButton(0, "860198-230332"),
        ],
    },
    callbackData: orderId,
    cancellationToken: ct);
```

Leave `name:` out for a template with numbered placeholders, and keep the parameters in the
order the placeholders appear. A media header takes the file the customer will actually see,
per message — `TemplateParameter.FromImage(MediaSource.FromId(mediaId))` — where the template
itself only ever held a sample. `FromMoney`, `FromDateTime`, `FromLocation` and
`CopyCodeButton` cover the other placeholder kinds.

A template that has not been approved, or whose parameters do not match, is rejected with
one of the `132xxx` codes, and none of them is retried: see [Errors](errors.md).

### Checking the values before the wave

Meta checks the values against the template on every single message, so a broadcast built
against the wrong signature does not fail once — it fails two thousand times, taking the
quality rating with it. The template says everything needed to catch that first:

```csharp
var template = await whatsApp.Templates.GetAsync(templateId, ct);

foreach (var row in rows)
{
    var message = Compose(row);
    var issues = template.Validate(message);

    if (issues.Count > 0)
    {
        report.Add(row, issues);   // issue.Description is written for whoever fixes the file
        continue;
    }

    await whatsApp.Messages.SendTemplateAsync(row.PhoneNumber, message, cancellationToken: ct);
}
```

`Validate` is pure and offline: read the template once, check the whole list against it. It
answers for what the template declares, and reports what is missing and what is extra rather
than a yes or a no — the report goes to an operator with a file to correct.

What it knows that a hand-written check tends not to:

- Numbered placeholders are counted by the **highest index**, not by how many appear. A body
  reading `only {{2}}` expects two values, because Meta fills them by position.
- A **name repeated** in a named template is one substitution, not two.
- The format comes from the template's own `ParameterFormat`. Named values are not matched by
  order, and numbered ones are not matched by name.
- A button's index is its **position among all the buttons**, whatever their kinds. A URL
  button sitting between two quick replies occupies index 1, and declaring it as a
  `quick_reply` is a bare `100` on every message. The payload of a quick reply is the
  sender's, not the template's, so leaving it out is allowed; a link with a placeholder in it
  is not.
- An authentication template has no body text to count placeholders in — Meta writes it — and
  still takes exactly one body value, the passcode.
- A button that opens a [Flow](flows.md#from-a-template) has to be filled on every message, even
  with nothing to hand the Flow.

Limits that depend on the values rather than on the template still come back from Meta: a
filled-in template longer than 1024 characters is `132005`, a newline inside a parameter is
`132007`.

### Who it goes to

The recipient is a phone number in international format — country code first, no leading
zero. Numbers are stored in E.164 with the leading `+`, and the Cloud API hands them back on
the webhook without one, so the client strips the punctuation for you: `+`, spaces, hyphens,
brackets and dots all come off, and `"+7 (700) 000-00-01"` and `"77000000001"` are the same
recipient — including for the per-recipient rate limit, which would otherwise pace them as
two.

A customer whose number WhatsApp withheld is addressed by their business-scoped user id
instead, in the same argument and exactly as the webhook gave it:

```csharp
await whatsApp.Messages.SendTextAsync("US.13491208655302741918", "Your order is on its way.", cancellationToken: ct);
```

A parent user id, `US.ENT.11815799212886844830`, works the same way.
[Customers without a phone number](webhooks.md#customers-without-a-phone-number) says where the
ids come from. Three things to know:

- A user id belongs to one business portfolio. A number owned by another portfolio cannot send
  to it.
- One-tap, zero-tap and copy-code authentication templates need the phone number. Sent to a
  user id they fail with `131062`, `BusinessScopedUserIdNotSupported`.
- The per-recipient rate limit is paced by what the message is addressed to, so a customer
  written to under both their number and their user id is paced as two. Meta may still count
  them as one and answer `131056`, which is retried as usual. Prefer the number when you have
  it.

Anything that is neither a number in disguise nor a user id is refused with an
`ArgumentException` before the call, rather than sent for Meta to answer with a bare `100`.

## Marketing templates and the Marketing Messages API

Meta is moving marketing templates off `/messages` and onto the Marketing Messages API,
`POST /{phone-number-id}/marketing_messages`:

| Date | What happens |
|---|---|
| 2025-11-19 | The Marketing Messages API is generally available. |
| 2027-03 | `131066` starts replacing `131049` for marketing messages held back on template quality or max price. |
| **2027-04-13** | Accounts created on or after this date cannot send marketing templates through `/messages`. |
| **2027-10-13** | No account can. Sending a marketing template through `/messages` is an error. |

Utility, authentication and service messages stay on `/messages`. Only the endpoint
changes: the template and its values are built exactly as above. The one setting that does not
follow is [`MessagingAccountId`](configuration.md#one-number-several-messaging-accounts): Meta
documents no way to choose the paying account here.

```csharp
await whatsApp.Messages.SendMarketingTemplateAsync(
    customer,
    new TemplateMessage { Name = "seasonal_sale", Language = "ru", Components = [...] },
    productPolicy: MarketingProductPolicy.Strict,
    cancellationToken: ct);
```

- `productPolicy`: what happens when the account has not finished onboarding. Left unset,
  Meta's default `CloudApiFallback` applies, and the message quietly goes out through the
  Cloud API. `Strict` makes it fail instead. Meta does not say what the fallback does for an
  account created after 13 April 2027, or for anyone after 13 October 2027, when the Cloud
  API no longer takes marketing templates; `Strict` is the setting whose behaviour does not
  depend on the answer.
- `shareMessageActivity`: overrides, for this message, whether reads and clicks are shared
  with Meta to optimise delivery. Left unset, the account's setting applies.
- `callbackData`: echoed back on the status webhooks, as for `SendTemplateAsync`. Meta's
  guide says the payload is the Cloud API's, but its request schema for the endpoint does not
  list the field, so check it on your account before relying on it.

It is paced against the same phone number budgets as every other send — throughput and the
per-recipient pair limit — and retried the same way. Meta does not say whether the Marketing
Messages API shares the number's Cloud API throughput; this library assumes it does, which
can only ever make it slower than necessary, never trip `130429`. There is no reply context:
a marketing template does not answer a message, and replies to it arrive on the ordinary
`messages` webhook like any other.

**Accepted is not delivered.** The returned `SentMessage.Status` is what Meta said up front.
`accepted` is the usual answer; `held_for_quality_assessment` and `paused` mean Meta is
holding the message back for now rather than delivering it straight away. Meta documents the
values, not what follows each, so treat the status webhook as the outcome, not the send.

**Time to live.** A marketing template can carry a validity period, `Template.TimeToLive`,
after which Meta stops trying to deliver it — useful for a sale that ends tonight. Meta
offers it for marketing templates only through the Marketing Messages API; on `/messages` it
is a utility and authentication feature. See [Managing templates](templates.md#time-to-live).

**Clicks.** Where Meta has enabled it, a tap on a link in a message sent this way arrives on
the `messages` webhook field as a `MarketingLinkClicked`: which part was tapped, and the
`ClickId` Meta also appends to the landing page URL. It names neither the message nor the
customer. For reporting through the Marketing API's Insights endpoint, which adds the
conversions a Meta Pixel or the Conversions API recorded, `Templates.GetAdLinksAsync` reads
the ad, ad set, campaign and ad account Meta linked the template to.

**Which way a message went** shows on its status webhook. `MessageStatusChanged.ConversationCategory`
is `marketing_lite` when the message was sent through the Marketing Messages API, and
`marketing_lite_dynamic` when it also had a max price. It is plain `marketing` when the
message fell back to the Cloud API. A message still billed as `marketing` after the switch
is traffic that will start failing once the Cloud API stops taking marketing templates.

### Onboarding

1. Accept the terms in WhatsApp Manager or the App Dashboard. Meta sends an `AccountUpdated`
   with `Event == AccountUpdateEvent.MarketingMessagesTermsSigned` for each account in the
   portfolio. Meta puts the portfolio, not the account, on that delivery's entry, so the
   account is read from `waba_info` into `BusinessAccountId`, and routing uses it too.
2. Wait until `Account.GetMarketingMessagesSettingsAsync()` reports
   `OnboardingStatus == MarketingMessagesOnboardingStatus.Onboarded`. On the way:
   - `Eligible` — the terms are not accepted yet;
   - `PendingInternalSetup` — Meta is finishing, which it says takes under ten minutes;
   - `PendingValidPaymentMethod` — the account needs a payment method in Business Settings.

   The `Ineligible*` statuses do not clear by waiting: the number is on the WhatsApp Business
   app, the account is restricted or uses the on-behalf-of model, or the country is not
   served. Until it is `Onboarded`, sends fall back to the Cloud API, or fail with `Strict`.
   `RawOnboardingStatus` holds a value this library does not know.
3. Optionally, call `Account.SetMarketingDisabledOnCloudApiAsync(true)`. From then on, a
   marketing template sent to `/messages` fails with `131063` instead of quietly going out
   the old way, and that error is the signal the routing below relies on. Do not set it
   before step 2: a fallback from `/marketing_messages` is then refused with the same
   `131063`.

### Choosing the endpoint

The library sends where it is told. Choosing the endpoint is the application's job, because
it depends on the template's **latest** category, and Meta can change that after approval,
for example moving a utility template to marketing. The status stays `APPROVED`, so nothing
in the send says the template moved. Meta's recommended routing:

1. Keep a map of (account, template name, language) → latest category, filled from
   `Templates.ListAsync`. Add a template once its category is known.
2. Update the map from `TemplateCategoryChanged`, and only from the completed change
   (`IsPending == false`, the new category in `Category`). The pending notice, with
   `CorrectCategory` and `ChangesAt`, is information, not a routing change.
3. `MARKETING` → `SendMarketingTemplateAsync`; every other category → `SendTemplateAsync`.
   With no entry for a template, read its category before sending.
4. When a category changes while a send is in flight, the send fails with a code that says
   so. Refresh the category and retry **once** on the other endpoint:
   - `131063` (`MarketingTemplatesDisabledOnCloudApi`) from `SendTemplateAsync` → retry with
     `SendMarketingTemplateAsync`;
   - `131055` or `134100` (`OnlyMarketingTemplatesSupported`, `OnlyMarketingMessagesSupported`)
     from `SendMarketingTemplateAsync` → retry with `SendTemplateAsync`.
5. Never switch endpoints on a timeout, a `WhatsAppException` with no response, a rate limit
   or a server error. The first send may have been accepted, and a second one would reach the
   customer twice. `131063` from `SendMarketingTemplateAsync` means a fallback to the Cloud
   API was blocked, and switching endpoints will not help. `134101` (`TemplateSyncing`) means a
   new template needs up to ten minutes before its first send.

```csharp
async Task<SentMessage> SendRoutedAsync(string to, TemplateMessage message, CancellationToken ct)
{
    var marketing = await categories.GetAsync(message.Name, message.Language, ct) == TemplateCategory.Marketing;

    try
    {
        return await SendAsync(marketing);
    }
    catch (WhatsAppApiException e) when (marketing
        ? e.Code is WhatsAppErrorCodes.OnlyMarketingTemplatesSupported or WhatsAppErrorCodes.OnlyMarketingMessagesSupported
        : e.Code is WhatsAppErrorCodes.MarketingTemplatesDisabledOnCloudApi)
    {
        await categories.RefreshAsync(ct);
        return await SendAsync(!marketing);
    }

    Task<SentMessage> SendAsync(bool toMarketing) => toMarketing
        ? whatsApp.Messages.SendMarketingTemplateAsync(to, message, cancellationToken: ct)
        : whatsApp.Messages.SendTemplateAsync(to, message, cancellationToken: ct);
}
```

Meta also changes how a marketing message sent this way looks, unless told not to: see
[automatic creative optimizations](templates.md#automatic-creative-optimizations).

## Interactive messages

Buttons are above. Three is the most WhatsApp allows; a list carries up to ten choices:

```csharp
await whatsApp.Messages.SendListAsync(customer, new ListMessage
{
    Body = "When suits you?",
    ButtonText = "Pick a slot",
    Sections =
    [
        new ListSection
        {
            Title = "Tomorrow",
            Rows =
            [
                new ListRow { Id = "slot:0900", Title = "09:00" },
                new ListRow { Id = "slot:1400", Title = "14:00", Description = "Afternoon" },
            ],
        },
    ],
}, cancellationToken: ct);
```

What the customer taps comes back as an `InteractiveReply` carrying the `Id` you set. A
`CallToActionMessage` renders a link as a button, and `SendLocationRequestAsync` asks the
customer to share where they are — the answer arrives as a `LocationMessage`, exactly as an
unprompted one would.

Meta's limits on these are tight, and it answers every one of them with a bare `100` that does
not say which field it objected to. They are checked before the send instead, with a message
naming the field and its actual length:

| | Reply buttons | List |
|---|---|---|
| Body | 1024 | 4096 |
| Header (text) | 60 | 60 |
| Footer | 60 | 60 |
| Buttons / rows | 3 buttons | 10 rows across at most 10 sections |
| Button or row title | 20 | 24 |
| Button or row id | 256 | 200 |
| Row description | — | 72 |
| Section title | — | 24 |
| Text on the list button | — | 20 |

The two body limits really do differ; both are Meta's own numbers. Note that a title is what
the customer reads and is short: plan for `Id` to carry the meaning and the title to carry the
label.

### Cards side by side

A carousel has 2 to 10 cards, each with a picture or a video, and either a link or quick replies:

```csharp
await whatsApp.Messages.SendCarouselAsync(customer, new CarouselMessage
{
    Body = "New this week:",
    Cards =
    [
        new CarouselCard
        {
            Header = InteractiveHeader.FromImage(MediaSource.FromLink(blueEcheveria)),
            Body = "*Blue Echeveria*",
            ButtonText = "Buy now",
            Url = new Uri("https://shop.example/blue-echeveria"),
        },
        new CarouselCard
        {
            Header = InteractiveHeader.FromImage(MediaSource.FromLink(pandaPlant)),
            Body = "*Panda Plant*",
            ButtonText = "Buy now",
            Url = new Uri("https://shop.example/panda-plant"),
        },
    ],
}, cancellationToken: ct);
```

For quick replies set `Buttons` instead of `ButtonText` and `Url`. Every card has the same kind
of button and the same number of them. A card's text takes 160 characters and two line breaks.

## Products from a catalog

The catalog has to exist in Commerce Manager and be connected to the account; its id is in the
catalog's settings there. A product is named by your own SKU, which Commerce Manager calls the
Content ID:

```csharp
await whatsApp.Messages.SendProductListAsync(customer, new ProductListMessage
{
    CatalogId = "123456789",
    Header = "Succulents",
    Body = "Easy to care for, all in stock.",
    Sections =
    [
        new ProductSection { Title = "Small", ProductIds = ["echeveria-s", "panda-s"] },
        new ProductSection { Title = "Large", ProductIds = ["echeveria-l"] },
    ],
}, cancellationToken: ct);
```

| Method | Shows |
|---|---|
| `SendProductAsync` | one product |
| `SendProductListAsync` | up to 30 products, in sections |
| `SendProductCarouselAsync` | 2 to 10 products side by side |
| `SendCatalogAsync` | a button that opens the whole catalog; it takes no catalog id |

**A list can go out shorter than you wrote it.** Products the catalog does not have are left out
and the send still succeeds. When none is found it fails with `131009`. Right after connecting a
catalog that may only mean it has not synced yet, so try again in ten minutes.

The customer's order arrives as an `OrderMessage`, and a question about a product as a message
with `ReferredProduct`. Both carry the same SKU as `ProductRetailerId`. Whether there is a cart
to order with is [a setting of the number](phone-numbers.md#the-cart-and-the-catalog).

Like everything here but templates, these need the 24-hour window to be open. Outside it there are
[product templates](templates.md#products-from-a-catalog) and
[carousel templates](templates.md#carousels).

## Media

Upload first, then send by id. A link works too, but Meta fetches it at send time, so a slow
host fails the send and the result is cached for ten minutes:

```csharp
await using var file = File.OpenRead("invoice.pdf");
var mediaId = await whatsApp.Media.UploadAsync(file, "application/pdf", "invoice.pdf", ct);

await whatsApp.Messages.SendDocumentAsync(
    customer,
    MediaSource.FromId(mediaId),
    caption: "Your invoice",
    fileName: "invoice-2026-08.pdf",
    cancellationToken: ct);
```

A document in a header takes its name the same way:
`TemplateParameter.FromDocument(media, fileName: "invoice-2026-08.pdf")` for a template, and
`InteractiveHeader.FromDocument(media, "invoice-2026-08.pdf")` above buttons.

Audio goes out as a file unless `voice: true` is set, which makes it a voice message: it
downloads by itself, shows your picture and can be transcribed.

```csharp
await whatsApp.Messages.SendAudioAsync(
    customer, MediaSource.FromId(recordingId), voice: true, cancellationToken: ct);
```

The file has to be mono Ogg with the Opus codec. The library sends an id or a link and cannot
check that. Above 512 KB WhatsApp shows a download icon instead of the play one.

The size limits Meta publishes — 5 MB for an image, 16 MB for audio and video, 100 MB for a
document — are checked before a byte goes up. An uploaded id lives for 30 days.

Which kind of attachment a file is follows from its media type, and one case never follows
from intuition: `image/webp` is a **sticker**, not an image — its own message type, with a
500 KB ceiling rather than 5 MB. `MediaKinds.For(mimeType)` is that mapping, and the limits
above are picked with it rather than beside it. Nothing in the media type tells a static
sticker from an animated one, which Meta allows 100 KB and 500 KB respectively, so the larger
applies here and the server has the final word.

What a customer sends arrives as a `MediaMessage` carrying an id and nothing else. Fetch the
bytes promptly — an id from a webhook expires after seven days — and dispose the result, which
owns the connection:

```csharp
public sealed class Attachments(IWhatsAppClient whatsApp) : IWhatsAppEventHandler<MediaMessage>
{
    public async Task HandleAsync(MediaMessage message, CancellationToken ct)
    {
        await using var media = await whatsApp.Media.DownloadAsync(message.MediaId, ct);
        await using var target = File.Create(Path.Combine("inbox", message.MediaId));
        await media.Content.CopyToAsync(target, ct);
    }
}
```

A media download is the one call that leaves the Graph API host, so where it goes is checked
before the token is attached: see [what the client refuses to
do](../README.md#a-few-things-the-client-refuses-to-do).

**Nothing caps how much a download reads.** An upload is measured against Meta's limits and
refused before it is sent; a download is a stream, and a stream that is capped is not one — so
the ceiling is yours. `MediaContent.FileSize` and the `Content-Length` behind it are what the
server said, not a promise about what will arrive, so size a buffer with them and count bytes
anyway:

```csharp
await using var media = await whatsApp.Media.DownloadAsync(message.MediaId, ct);
await using var target = File.Create(path);

var buffer = new byte[81920];
long total = 0;

for (int read; (read = await media.Content.ReadAsync(buffer, ct)) > 0;)
{
    if ((total += read) > MaxAttachmentBytes)
    {
        throw new InvalidOperationException("This attachment is larger than we accept.");
    }

    await target.WriteAsync(buffer.AsMemory(0, read), ct);
}
```

Where the ceiling should be is your call and not the library's: an inbox that keeps
attachments wants a different one from a bot that reads a QR code and throws the image away.

