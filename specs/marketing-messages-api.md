# Spec: Marketing Messages API for WhatsApp

Status: agreed, not implemented. Target release: **0.6.0** (minor). Branch:
`feature/marketing-messages-api` off `develop`.

## Why

Meta is moving marketing templates off the Cloud API `/messages` endpoint onto
`POST /{phone-number-id}/marketing_messages` (the Marketing Messages API, "MM API",
formerly MM Lite):

| Date | What happens |
|---|---|
| 2025-11-19 | MM API generally available. |
| 2026-10-13 | Sunset announced. |
| **2027-04-13** | Messaging accounts created on or after this date cannot send marketing templates through `/messages`. |
| 2027-03 | `131066` starts replacing `131049` for marketing messages held back on template quality or max price. |
| **2027-10-13** | No account can send marketing templates through `/messages`; doing so is an error. Utility, authentication and service messages stay on `/messages`. |

The main consumer, ProfitDay.Messenger, sends templates through
`IWhatsAppClient.Messages.SendTemplateAsync`. This change is the library, its documentation
and the release only. The messenger is not touched.

## Sources

Checked on 2026-12-08. Meta's pages are the source of truth; anything below that they do not
state is listed under [Unconfirmed](#unconfirmed).

- MM API overview (timeline): `developers.facebook.com/documentation/business-messaging/whatsapp/marketing-messages/overview`
- Send marketing messages (body, `product_policy`, `message_activity_sharing`, creative
  optimizations, `disable_marketing_messages_on_cloud_api`, `131063`, status webhooks):
  `.../marketing-messages/send-marketing-messages`
- Route template messages by category (the routing algorithm): `.../marketing-messages/route-template-messages`
- Onboarding (`marketing_messages_onboarding_status`, `MM_LITE_TERMS_SIGNED`): `.../marketing-messages/onboarding`
- Max price (`131061`, `131065`, `marketing_lite_dynamic`, `MARKETING_LITE_DYNAMIC`): `.../marketing-messages/pricing`
- Error codes (MM API table: `131055`, `131066`, `134100`, `134101`, `134102`, `132018`; `131063`): `.../whatsapp/support/error-codes`
- `account_update` webhook reference (`waba_info` shapes): `.../whatsapp/webhooks/reference/account_update`
- Graph API reference, WhatsApp Business Account (the eight onboarding status values):
  `developers.facebook.com/docs/graph-api/reference/whats-app-business-account/`
- Marketing Messages API endpoint reference (request schema): `.../reference/whatsapp-business-phone-number/marketing-messages-lite-api`

## Out of scope

- Choosing the endpoint inside the library (a category cache, an automatic retry on the
  other path). That is the consumer's decision; the library documents Meta's algorithm.
- Max price: no `optimization_spec`, no `bid_spec`, no `per_message_bid_multiplier`, no
  reach estimates. A template that already has a max price is sent unchanged.
- Sending by business-scoped user id (`recipient`).
- The partner Intent API (`onboard_partners_to_mm_lite`) and its error `1752041`.
- New dependencies.

## 1. Sending

### Decision: a method on `IMessagesApi`

The MM API is the same phone number, the same pacing budgets (throughput and the
sender–recipient pair) and the same response as `/messages`. Only the path and two optional
fields differ. A separate `IMarketingMessagesApi` would add a facade property, a DI
registration and an interface for one method. Either shape breaks implementers of the
interfaces, which 0.x allows. The method takes a `TemplateMessage` and nothing else, so text,
media and interactive messages cannot be sent this way. Whether a template is marketing is
known only to Meta, which answers a utility or authentication template with `131055` or
`134100`. The type system cannot prevent that.

### Public API

```csharp
namespace Wapper.Messages;

/// What /marketing_messages does when the account has not finished MM API onboarding.
public enum MarketingProductPolicy
{
    /// Send through the Cloud API instead. Meta's default.  -> "CLOUD_API_FALLBACK"
    CloudApiFallback,

    /// Fail rather than fall back.                         -> "STRICT"
    Strict,
}

public interface IMessagesApi
{
    // ... existing members unchanged ...

    /// Sends an approved marketing template through the Marketing Messages API.
    Task<SentMessage> SendMarketingTemplateAsync(
        string to,
        TemplateMessage template,
        MarketingProductPolicy? productPolicy = null,
        bool? shareMessageActivity = null,
        CancellationToken cancellationToken = default);
}
```

No `callbackData` and no `replyToMessageId`. Meta's request schema for `/marketing_messages`
lists neither `biz_opaque_callback_data` nor `context` and says additional properties are not
allowed. That schema is incomplete (it also omits the documented `recipient` and `bid_spec`),
so the fields may well work. They are left out until Meta confirms them. ProfitDay uses
neither on templates, and `Raw` can send either meanwhile.

### Wire

```
POST /{phone-number-id}/marketing_messages
{
  "messaging_product": "whatsapp",
  "recipient_type": "individual",
  "to": "<normalized recipient>",
  "type": "template",
  "template": { ...exactly what SendTemplateAsync builds... },
  "product_policy": "STRICT",            // only when productPolicy is not null
  "message_activity_sharing": false      // only when shareMessageActivity is not null
}
```

- Reuse the existing send path: `SendAsync` in `MessagesApi` gains the endpoint (path
  suffix) and the operation name as parameters. `SendMessagePayload` gains two nullable
  properties, `product_policy` and `message_activity_sharing`, which are never written when
  null. The template is built with `template.ToPayload()`, exactly as `SendTemplateAsync`
  builds it. Recipient normalization and argument checks are the same.
- `GraphRequest`: `Kind = GraphCallKind.Message`, `Recipient` set, so the throughput and
  pair budgets pace it exactly like `/messages`. `Operation = "marketing_messages.send_template"`.
- Response: same shape as `/messages`. `messages[0].id` → `SentMessage.Id`,
  `contacts[0].wa_id` → `RecipientId`, and `messages[0].message_status` → `Status`
  (`accepted`, `held_for_quality_assessment`, `paused`), passed through as a string. A
  missing id throws `WhatsAppException`, as today.
- Retries, the limiter, `WhatsAppApiException` and diagnostics are those of every other
  send.

## 2. Errors

New constants in `WhatsAppErrorCodes` and new rules in `WhatsAppErrorExtensions.Classify`.
Every one is confirmed on a Meta page listed above. The client's retry table is `Classify`,
so none of these is retried automatically.

| Code | Constant | Meta's meaning | `Kind` | `CanRetry` |
|---|---|---|---|---|
| 131055 | `OnlyMarketingTemplatesSupported` | `/marketing_messages` got a non-template, utility or authentication message. | `RequestRejected` | no |
| 134100 | `OnlyMarketingMessagesSupported` | `/marketing_messages` got a utility or authentication template (v23.0+). | `RequestRejected` | no |
| 131063 | `MarketingTemplatesDisabledOnCloudApi` | A marketing template reached `/messages` after `disable_marketing_messages_on_cloud_api`, or a `/marketing_messages` fallback was blocked by it. | `RequestRejected` | no |
| 131061 | `MaxPriceTemplateNotSupportedOnCloudApi` | A template with a max price was sent to `/messages`. | `RequestRejected` | no |
| 131065 | `MaxPriceNotSupportedInRecipientCountry` | A max-price template sent to a country where max price is unavailable. | `RequestRejected` | no |
| 131062 | `BusinessScopedUserIdNotSupported` | A BSUID recipient for a max-price or authentication template. | `RequestRejected` | no |
| 132018 | `TemplateValidationError` | The parameters do not fit the template (MM API table). | `RequestRejected` | no |
| 134102 | `TemplateUnavailable` | Ad sync failed for the template, or the account is not eligible. Arrives as HTTP 500. | `RequestRejected` | no |
| 134101 | `TemplateSyncing` | A new template, or one idle for 7+ days, is still syncing; up to 10 minutes. | `RateLimited` | no |
| 131066 | `MarketingMessageNotDelivered` | From March 2027: not delivered to this user on template quality or max price. | `RateLimited` | no |

Rationale:
- The "wrong endpoint for this category" codes (`131055`, `134100`, `131063`) are
  `RequestRejected`: the call as composed will never be accepted. Switching endpoints is the
  consumer's routing decision, documented in `docs/sending.md`.
- `134101` sits with `FlowThrottled`. It clears with time, but not in the seconds a backoff
  waits, and repeating it only spends calls.
- `134102` is `RequestRejected` rather than `AccountBlocked`, so that one template's failed
  sync does not stop a whole run.
- `131066` sits next to `131049` (`PerUserMarketingLimitReached`).

`docs/errors.md` gets a "Marketing Messages API" section with this table and the note that
`131063` from `/marketing_messages` means the fallback was blocked, so switching endpoints
will not help.

## 3. Business account settings

### Automatic creative optimizations model

Shared by the account and by templates. Namespace `Wapper.Templates`.

```csharp
public static class CreativeFeature
{
    public const string ImageBrightnessAndContrast = "image_brightness_and_contrast";
    public const string ImageTouchups = "image_touchups";
    public const string AddTextOverlay = "add_text_overlay";
    public const string ImageAnimation = "image_animation";
    public const string ImageBackgroundGeneration = "image_background_gen";
    public const string AutoPromotionTag = "auto_promotion_tag";
    public const string TextExtractionForHeadline = "text_extraction_for_headline";
    public const string TextExtractionForTapTarget = "text_extraction_for_tap_target";
    public const string ProductExtensions = "product_extensions";
    public const string TextFormattingOptimization = "text_formatting_optimization";

    /// Every key above, in this order.
    public static IReadOnlyList<string> Known { get; }
}

public enum CreativeFeatureEnrollment { Unknown, OptIn, OptOut }   // "OPT_IN" / "OPT_OUT"

public sealed record CreativeFeatureSet
{
    public static CreativeFeatureSet Empty { get; }

    /// Keys are lower-case; reading normalizes Meta's upper-case template keys.
    public IReadOnlyDictionary<string, CreativeFeatureEnrollment> Features { get; init; }

    /// Every key in CreativeFeature.Known set to OptOut.
    public static CreativeFeatureSet OptOutAll();

    /// A copy with one key set. The key is lower-cased; Unknown is refused.
    public CreativeFeatureSet With(string key, CreativeFeatureEnrollment enrollment);
}
```

Rules:
- Keys are free strings. Meta adds keys without notice, and an unknown key read from Meta
  stays in `Features` and goes back out unchanged.
- **Writing:** `{"degrees_of_freedom_spec":{"creative_features_spec":{"<key>":{"enroll_status":"OPT_OUT"}}}}`,
  keys lower-case. Entries whose value is `Unknown` are skipped: Meta documents the
  account-level write as partial ("the keys you wish to modify"), so a skipped key keeps its
  value at Meta. A write with nothing left to send throws `ArgumentException` before the
  call.
- **Reading:** one tolerant reader handles the three shapes Meta documents. An unrecognized
  shape gives an empty set rather than failing the read:
  - template read: `{"creative_features_spec":[{"key":"IMAGE_TOUCHUPS","value":{"enroll_status":"OPT_OUT"}}]}`
  - account read: `{"data":[{"creative_features_spec":[{"image_touchups":"OPT_IN", ...}]}]}`
  - the write shape, for symmetry: `{"creative_features_spec":{"image_touchups":{"enroll_status":"OPT_IN"}}}`
- An unknown enrollment string reads as `Unknown`.
- `OptOutAll()` covers the keys known at release time. A key Meta adds later is opted in by
  default on templates. The docs say to re-apply after upgrading the package.

### Account methods

```csharp
namespace Wapper.Accounts;

public enum MarketingMessagesOnboardingStatus
{
    Unknown,
    Eligible,                           // ELIGIBLE
    Onboarded,                          // ONBOARDED
    PendingValidPaymentMethod,          // PENDING_VALID_PAYMENT_METHOD
    PendingInternalSetup,               // PENDING_INTERNAL_SETUP
    IneligibleOnBehalfOfWaba,           // INELIGIBLE_ON_BEHALF_OF_WABA
    IneligibleInactiveOrRestricted,     // INELIGIBLE_INACTIVE_OR_RESTRICTED
    IneligibleCountryNotSupported,      // INELIGIBLE_COUNTRY_NOT_SUPPORTED
    IneligibleUsingWhatsAppBusinessApp, // INELIGIBLE_USING_WHATSAPP_BUSINESS_APP
}

public sealed record MarketingMessagesSettings
{
    public MarketingMessagesOnboardingStatus OnboardingStatus { get; init; }
    public string? RawOnboardingStatus { get; init; }

    /// disable_marketing_messages_on_cloud_api; null when Meta did not return it.
    public bool? MarketingDisabledOnCloudApi { get; init; }

    public CreativeFeatureSet CreativeFeatures { get; init; } = CreativeFeatureSet.Empty;
}

public interface IWhatsAppAccountApi
{
    // ... existing members unchanged ...

    /// GET /{waba}?fields=marketing_messages_onboarding_status,
    ///     disable_marketing_messages_on_cloud_api,degrees_of_freedom_spec
    Task<MarketingMessagesSettings> GetMarketingMessagesSettingsAsync(
        CancellationToken cancellationToken = default);

    /// POST /{waba} {"disable_marketing_messages_on_cloud_api": <disabled>}
    Task SetMarketingDisabledOnCloudApiAsync(
        bool disabled,
        CancellationToken cancellationToken = default);

    /// POST /{waba} {"degrees_of_freedom_spec":{"creative_features_spec":{...}}}
    Task SetCreativeFeaturesAsync(
        CreativeFeatureSet features,
        CancellationToken cancellationToken = default);
}
```

- All three calls are `GraphCallKind.Management` and require `WhatsAppBusinessAccountId`,
  like the existing account calls. `RequestAsync` in `WhatsAppAccountApi` takes the path
  instead of hard-coding `subscribed_apps`. Operations: `account.get_marketing_messages_settings`,
  `account.set_marketing_disabled_on_cloud_api`, `account.set_creative_features`. The
  `{"id": ...}` response to a POST is ignored.
- The XML doc on `SetMarketingDisabledOnCloudApiAsync` states Meta's warning: enable it only
  once `OnboardingStatus` is `Onboarded`. Before that, `/marketing_messages` with the default
  fallback also starts failing with `131063`.

## 4. Templates

- `Template.CreativeFeatures : CreativeFeatureSet?`. Null means not set on a template being
  written, and not returned on a template being read.
- `CreateAsync` and `UpdateAsync` add `degrees_of_freedom_spec` to the payload when it is
  not null, and leave it out otherwise. `UpdateAsync` still replaces the components wholesale.
- New `ITemplatesApi.SetCreativeFeaturesAsync(string templateId, CreativeFeatureSet features, CancellationToken)`:
  `POST /{template-id}` with only `degrees_of_freedom_spec`, and the components untouched.
  Operation `templates.set_creative_features`. This is the way to change an approved template
  without a content edit (one a day, ten in 30 days, re-review). It is also the only way for a
  template that `UpdateAsync` refuses because it has unknown components.
- Reading: `degrees_of_freedom_spec` is added to `TemplatesApi.Fields`, so `ListAsync` and
  `GetAsync` fill `CreativeFeatures`. **Release gate:** see the [live check](#live-check). If
  Graph rejects the field on any template or account, it comes out of `Fields` before release
  and reading moves to a separate call.

## 5. Webhooks

Existing behaviour to pin with tests (no code change expected):
- `MessageStatusChanged.ConversationCategory` is a string taken from `pricing.category`,
  falling back to `conversation.origin.type`. `marketing_lite` and `marketing_lite_dynamic`
  must arrive verbatim. A `pricing.cost` object (`{"amount":0.035,"currency":"USD"}`, sent
  with max price) must not break the parse.
- `template_category_update` is already typed as `TemplateCategoryChanged`: `IsPending`,
  `CorrectCategory`, `ChangesAt`, `PreviousCategory`. Confirm the existing tests in
  `ManagementWebhookTests` cover the pending notice and the completed change. Add Meta's
  completed sample (`UTILITY` → `MARKETING`, language `en-US`) if it is not there; routing
  depends on it.

Changes:
- `AccountUpdateEvent.MarketingMessagesTermsSigned` ← `MM_LITE_TERMS_SIGNED`.
- `AccountUpdated` reads `value.waba_info`:
  - `BusinessAccountId` = `waba_info.waba_id` when present, else `entry.id`. In Meta's samples
    for `MM_LITE_TERMS_SIGNED` and `PARTNER_*`, `entry.id` is a business portfolio id, not the
    account the event is about.
  - new `OwnerBusinessId` = `waba_info.owner_business_id`.
  - new `EntryId` = `entry.id`, exactly as sent.
- `WhatsAppWebhookParser.ReadOrigins`: an entry that holds a `waba_id` inside a `waba_info`
  object yields its origin with that WABA instead of `entry.id`. Distinct values each become
  an origin, under the existing `MaxOrigins` and `MaxIdLength` caps. Without this, the default
  resolver matches nothing and answers 403. Safety is unchanged: the scan only picks the app
  secret, and the signature still has to verify.
- `Analytics.PricingCategory.MarketingLiteDynamic` ↔ `MARKETING_LITE_DYNAMIC`, read and
  written in `AnalyticsApi`.

## 6. Documentation

- `docs/sending.md`: new section "Marketing templates and the Marketing Messages API" with:
  - the dates table above;
  - `SendMarketingTemplateAsync` with `MarketingProductPolicy` and `shareMessageActivity`;
  - how to tell where a message went: `pricing.category` is `marketing_lite` on the MM API
    and `marketing` when it fell back to the Cloud API;
  - onboarding: check `GetMarketingMessagesSettingsAsync` for `Onboarded`, listen for
    `MarketingMessagesTermsSigned`, and only then call `SetMarketingDisabledOnCloudApiAsync(true)`;
  - Meta's routing algorithm, implemented by the consumer:
    1. Keep a map of (account, template name, language) → latest category, filled from
       `Templates.ListAsync`.
    2. Update it only on a completed `TemplateCategoryChanged` (`IsPending == false`), using
       the new category. A pending notice is information, not a routing change.
    3. `MARKETING` → `SendMarketingTemplateAsync`; any other category → `SendTemplateAsync`.
       With no entry, read the category first.
    4. `131063` from `/messages` → refresh the category and retry once through
       `/marketing_messages`. `131055` or `134100` from `/marketing_messages` → refresh and
       retry once through `/messages`.
    5. Never switch endpoints on a timeout, a `WhatsAppException` without a response, a
       rate limit or a 5xx: the first send may have been accepted. `131063` from
       `/marketing_messages` means the fallback was blocked; switching will not help.
- `docs/templates.md`: section "Automatic creative optimizations": what Meta changes (filters,
  headline and tap-target extraction, text formatting, and more coming), `OptOutAll()` at the
  account and template level, `SetCreativeFeaturesAsync` for approved templates, keys added
  later are on by default, and the unconfirmed precedence and defaults (see below).
- `docs/errors.md`: section 2 above.
- `docs/coverage.md`: rows for `POST /{phone}/marketing_messages`, for `GET/POST /{waba}`
  (the three fields, `AccountApiTests`) and for `POST /{template}` creative features. Update
  the `account_update` row (eleven events typed, `waba_info`). Narrow the "Reading the
  WhatsApp Business Account" not-covered row to the remaining fields.
- `CHANGELOG.md`, `## 0.6.0`:
  - **Added:** everything above.
  - **Changed:**
    - `AccountUpdated.BusinessAccountId` now comes from `waba_info.waba_id` when present.
    - Webhook tenant resolution uses it too.
    - New interface members on `IMessagesApi`, `ITemplatesApi` and `IWhatsAppAccountApi`
      break custom implementations and mocks.

## 7. Tests

All in `tests/Wapper.Tests`, against the existing fake handler.

- `MessagesApiTests`:
  - path is `{phone}/marketing_messages`;
  - body equals the `SendTemplateAsync` body for the same template, plus nothing else when
    both options are null;
  - `product_policy` is `STRICT` / `CLOUD_API_FALLBACK`;
  - `message_activity_sharing` is `true` / `false`;
  - `message_status: held_for_quality_assessment` → `SentMessage.Status`;
  - a `131055` answer → `WhatsAppApiException` with the code and no retry;
  - pacing: the pair budget is charged for the recipient.
- `ErrorClassificationTests`: every new code → its `Kind` / `CanRetry` from the table.
- `TemplatesApiTests`:
  - create with `OptOutAll()` writes ten lower-case keys as `OPT_OUT`;
  - create and update without `CreativeFeatures` write no `degrees_of_freedom_spec`;
  - `SetCreativeFeaturesAsync` posts only the spec to `/{template}`;
  - reading Meta's upper-case template shape gives lower-case keys;
  - an unknown key (`profile_end_card`) survives read → `SetCreativeFeaturesAsync` unchanged;
  - an `Unknown` enrollment is not written;
  - an absent field reads as null.
- `AccountApiTests`:
  - the GET path and fields;
  - all three values parsed from Meta's documented account shape;
  - an unknown onboarding status keeps its raw string;
  - both POST bodies.
- `AccountWebhookTests`: Meta's `MM_LITE_TERMS_SIGNED` sample gives the typed event, with
  `BusinessAccountId` = the `waba_id`, plus `OwnerBusinessId` and `EntryId`. A `PARTNER_ADDED`
  sample is read the same way.
- `WebhookRoutingTests` (or `MultiTenantWebhookTests`):
  - a signed `MM_LITE_TERMS_SIGNED` delivery whose `entry.id` is unknown but whose `waba_id`
    is a configured tenant → 200, and the handler runs;
  - an unknown `waba_id` → 403.
- `WebhookParserTests`: statuses with `marketing_lite`, and with `marketing_lite_dynamic`
  plus a `cost` object, in `pricing.category` and `conversation.origin.type`.
- `AnalyticsApiTests`: `MARKETING_LITE_DYNAMIC` both ways.
- `samples/Wapper.AotSmoke`: one `SendMarketingTemplateAsync` through the fake handler and one
  `MM_LITE_TERMS_SIGNED` parse, so the new source-generated paths run under AOT.

Done means:
- the full suite is green, run as the repository's notes say: `Wapper.Tests.exe` directly,
  with an absolute solution path for `dotnet test`;
- the AOT smoke publishes and runs with no new trim or AOT warnings;
- no reflection-based `System.Text.Json` overloads: new payloads go into `WhatsAppJsonContext`.

## 8. Commits and release

Conventional Commits, one step each, on `feature/marketing-messages-api`:

1. `docs(spec): marketing messages API`
2. `feat(errors): Marketing Messages API error codes`
3. `feat(messages): send marketing templates through /marketing_messages`
4. `feat(templates): automatic creative optimizations on templates`
5. `feat(accounts): marketing messages settings on the business account`
6. `feat(webhooks): MM_LITE_TERMS_SIGNED and waba_info routing`
7. `feat(analytics): marketing_lite_dynamic pricing category`
8. `docs: Marketing Messages API, routing and creative optimizations`
9. `chore(release): 0.6.0` (CHANGELOG heading, as `0.5.0` did)

**Nothing is pushed and nothing is released without the owner's explicit go-ahead.** After
that: PR into `develop` with a merge commit, then the release per `CLAUDE.md`. That means a
PR `develop` → `master`, the bare tag `0.6.0` on the merge commit, the tag push triggering
the NuGet workflow, and a back-merge of `master` into `develop`.

## Live check

Run by the owner before the release, on ProfitDay's account, with a token that has
`whatsapp_business_management` (placeholders, no secrets in the repository):

```powershell
curl.exe -s "https://graph.facebook.com/v26.0/$env:WABA_ID/message_templates?fields=id,name,category,degrees_of_freedom_spec&limit=20" -H "Authorization: Bearer $env:WA_TOKEN"
curl.exe -s "https://graph.facebook.com/v26.0/$env:WABA_ID?fields=marketing_messages_onboarding_status,disable_marketing_messages_on_cloud_api,degrees_of_freedom_spec" -H "Authorization: Bearer $env:WA_TOKEN"
```

Pass when both answer 200, and the listing includes at least one non-marketing template. The
actual shapes returned are pasted into the report and compared with the reader's tests.

**Result, 2026-12-08:** passed. Both calls answered 200 on an onboarded account with 33
templates, utility and authentication among them. Templates read back in the documented
shape, or without the field; the account returned no `degrees_of_freedom_spec` at all, which
reads as an empty set. Meta returned four keys beyond the documented ten
(`hyperlink_formatting`, `image_banner`, `image_end_card`, `dynamic_cta_text`), now in
`CreativeFeature.Known`. Writing them was not tried on the live account.

## Unconfirmed

To be restated in the final report:

- Whether `/marketing_messages` accepts `biz_opaque_callback_data` and `context`. Left out.
- Whether requesting `degrees_of_freedom_spec` can fail on some templates or accounts.
  Covered by the live check.
- Whether `POST /{template}` with only `degrees_of_freedom_spec` counts as a content edit.
  The max price page says `optimization_spec`-only edits do not; assumed the same.
- Defaults and precedence of creative optimizations. Meta says templates are opted in by
  default and the account is opted out by default, and does not say whether the account or
  the template setting wins.
- Whether MM API sends share the phone number's Cloud API throughput budget. Assumed, and
  paced as such.
- Which `entry.id` a directly integrated business receives on `MM_LITE_TERMS_SIGNED`. Handled
  either way by preferring `waba_info.waba_id`.
- Which code the Cloud API returns for marketing templates after 2027-10-13. Meta says only
  "an error". `131063` is documented only for the opt-in flag.
- What `CLOUD_API_FALLBACK` does for accounts created after 2027-04-13 or after the sunset.
  `Strict` is the way to be sure.
