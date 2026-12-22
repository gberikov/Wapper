# What is covered

The Cloud API surface this library types, endpoint by endpoint and webhook field by field,
against Graph API `v26.0` as documented by Meta in June 2026, and in December 2026 for what
0.9.0 added. A row is here because a test
in this repository exercises it against a recorded or documented payload; the count of rows
says nothing about the fraction of the Cloud API covered, and neither does the count of
tests. What is not here is listed at the end, so nobody has to find out by looking for a
method that does not exist.

Anything not in the table can still be called through [`Raw`](raw.md), which paces, retries
and reports errors the same way and reads the response as a type of your own.

## Sending

Every send takes a phone number or a business-scoped user id, parent ones included, and every
send through `/messages` carries `messaging_account_id` when the tenant sets it
(`MessagesApiTests`).

| Endpoint | Method | Variants | Limits and notes | Test |
|---|---|---|---|---|
| `POST /{phone}/messages` | `Messages.SendTextAsync` | body, preview URL, reply context | 4096 characters | `MessagesApiTests` |
| `POST /{phone}/messages` | `Messages.SendImageAsync`, `SendVideoAsync`, `SendAudioAsync`, `SendDocumentAsync`, `SendStickerAsync` | by media id or link, caption, file name, voice messages | sizes in `MediaLimits` | `MessagesApiTests`, `MediaKindsTests` |
| `POST /{phone}/messages` | `Messages.SendLocationAsync`, `SendContactsAsync` | | | `MessagesApiTests` |
| `POST /{phone}/messages` | `Messages.SendReactionAsync`, `RemoveReactionAsync` | | | `MessagesApiTests` |
| `POST /{phone}/messages` | `Messages.SendButtonsAsync`, `SendListAsync`, `SendCallToActionAsync`, `SendLocationRequestAsync` | reply buttons, list, CTA URL, location request | button and row counts checked before the send | `MessagesApiTests`, `InteractiveLimitTests` |
| `POST /{phone}/messages` | `Messages.SendTemplateAsync` | text/media/location header, document file name, body, buttons: quick reply, URL, copy code, OTP, Flow; named and numbered placeholders | `Template.Validate` before the send | `MessagesApiTests`, `TemplateValidationTests` |
| `POST /{phone}/marketing_messages` | `Messages.SendMarketingTemplateAsync` | product policy, message activity sharing, callback data | marketing templates only; same pacing as `/messages` | `MarketingMessagesTests` |
| `POST /{phone}/messages` | `Messages.SendProductAsync`, `SendProductListAsync`, `SendCatalogAsync`, `SendProductCarouselAsync` | products by catalog id and SKU | the products Meta left out of a list are not reported by the send | `ProductAndCarouselTests` |
| `POST /{phone}/messages` | `Messages.SendCarouselAsync` | image and video cards with a link or quick replies | how a tap on a card's quick reply arrives is not confirmed | `ProductAndCarouselTests` |
| `POST /{phone}/messages` | `Messages.SendFlowAsync` | draft and published Flows, first screen data | inside the 24-hour window; a template with a Flow button outside it | `FlowsApiTests` |
| `POST /{phone}/messages` | `Messages.MarkAsReadAsync` | read, typing indicator | | `MessagesApiTests` |
| Media | `Media.UploadAsync`, `GetAsync`, `DownloadAsync`, `DeleteAsync` | seekable and forward-only streams; download by id or by `MediaInfo` | download hosts are checked before the token is presented | `MediaApiTests`, `SecurityTests` |

## Managing the account

| Endpoint | Method | Variants | Limits and notes | Test |
|---|---|---|---|---|
| `GET/POST/DELETE /{waba}/message_templates`, `POST /{template}` | `Templates.ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `UpdateCategoryAsync`, `DeleteAsync`, `DeleteByNameAsync`, `UploadHeaderSampleAsync` | paged listing; text, media and location headers; quick reply, URL, phone, copy code, OTP and Flow buttons | components this library does not know are read by type and refuse an update rather than being dropped; carousel and limited-time-offer components are among them | `TemplatesApiTests`, `TemplateInspectionTests`, `ResumableUploadTests` |
| `GET /{template}` ad links | `Templates.GetAdLinksAsync` | `ad_id`, `ad_adset_id`, `ad_campaign_id`, `ad_account_id` | a call of its own, never part of an ordinary template read | `CreativeFeaturesTests` |
| `POST /{template}` `degrees_of_freedom_spec` | `Templates.SetCreativeFeaturesAsync`; `Template.CreativeFeatures` on read, create and update | all three shapes Meta reads and writes; unknown keys kept | `Unknown` values are never written back | `CreativeFeaturesTests` |
| `GET/POST /{waba}` | `Account.GetMarketingMessagesSettingsAsync`, `SetMarketingDisabledOnCloudApiAsync`, `SetCreativeFeaturesAsync` | `marketing_messages_onboarding_status` (eight values), `disable_marketing_messages_on_cloud_api`, `degrees_of_freedom_spec` | | `AccountApiTests` |
| `GET /{waba}` | `Account.GetAsync` | name, time zone, template namespace, review and verification status, country, ownership, location | the billing fields are not read | `AccountApiTests` |
| `GET /{waba}/phone_numbers`, `GET /{phone}` | `PhoneNumbers.ListAsync`, `GetAsync` | quality, throughput, messaging limit, name status, platform, account mode | | `PhoneNumbersApiTests` |
| `GET/POST /{phone}/whatsapp_commerce_settings` | `PhoneNumbers.GetCommerceSettingsAsync`, `UpdateCommerceSettingsAsync` | cart and catalog visibility | — | `PhoneNumbersApiTests` |
| `GET /{phone}?fields=health_status` | `PhoneNumbers.GetHealthAsync` | number, account, business and app, with errors and caveats | `can_receive_call_sip` is not read | `PhoneNumbersApiTests` |
| `GET/POST /{phone}` `webhook_configuration` | `PhoneNumbers.GetWebhookCallbacksAsync`, `SetWebhookOverrideAsync`, `RemoveWebhookOverrideAsync` | the number's, the account's and the app's | https, 200 characters | `PhoneNumbersApiTests` |
| `POST /{phone}/request_code`, `verify_code`, `register`, `deregister`; `POST /{phone}` for the PIN | `PhoneNumbers.RequestVerificationCodeAsync`, `VerifyAsync`, `RegisterAsync`, `DeregisterAsync`, `SetTwoStepPinAsync` | data localization region | registration and code requests are never retried | `RegistrationTests` |
| `GET/POST /{phone}/whatsapp_business_encryption` | `PhoneNumbers.GetEncryptionKeyAsync`, `SetEncryptionKeyAsync` | | | `PhoneNumbersApiTests` |
| `GET/POST /{phone}/whatsapp_business_profile` | `BusinessProfile.GetAsync`, `UpdateAsync`, `SetPictureAsync` | | picture goes through the resumable upload | `BusinessProfileApiTests` |
| `GET/POST/DELETE /{waba}/subscribed_apps` | `Account.SubscribeAsync`, `GetSubscribedAppsAsync`, `UnsubscribeAsync` | alternate callback URL | subscribing without one removes it | `AccountApiTests` |
| `GET/POST/DELETE /{waba}/flows`, `/{flow}`, `/{flow}/assets`, `/{flow}/publish`, `/{flow}/deprecate` | `Flows.ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `UpdateJsonAsync`, `PublishAsync`, `DeprecateAsync`, `DeleteAsync`, `GetPreviewAsync`, `ListAssetsAsync` | health and preview on read; JSON from a string or a stream | | `FlowsApiTests` |
| `GET /{waba}?fields=analytics…`, `conversation_analytics…`, `pricing_analytics…`; `GET /{waba}/template_analytics` | `Analytics.GetMessagingAsync`, `GetConversationsAsync`, `GetPricingAsync`, `GetTemplatesAsync` | granularity, phone number and country filters | | `AnalyticsApiTests` |

## Webhook fields

| Field | Event | Variants read | Test |
|---|---|---|---|
| `messages` | `TextMessage`, `MediaMessage`, `LocationMessage`, `ContactsMessage`, `ReactionMessage`, `InteractiveReply`, `FlowReply`, `TemplateButtonReply`, `OrderMessage`, `WelcomeRequest`, `SystemMessage`, `UnsupportedMessage`, `UnknownMessage`, `MessageStatusChanged`, `WebhookError`, `MarketingLinkClicked` | context, forwarding, referral, referred product, identity change; statuses with pricing and conversation, `marketing_lite` and `marketing_lite_dynamic` included; `user_actions` link clicks; senders and recipients with a business-scoped user id and no phone number, usernames, changed user ids; the group of a group message; one unreadable item costs that item alone | `WebhookParserTests`, `WebhookCoverageTests`, `WebhookSilentLossTests`, `BusinessScopedUserIdTests` |
| `user_preferences` | `MarketingPreferenceChanged` | array and flat forms, with a phone number or a user id | `WebhookCoverageTests`, `BusinessScopedUserIdTests` |
| `message_template_status_update` | `TemplateStatusChanged` | reason, rejection info, other info | `TemplateWebhookTests` |
| `message_template_quality_update` | `TemplateQualityChanged` | | `TemplateWebhookTests` |
| `template_category_update` | `TemplateCategoryChanged` | pending (with `correct_category` and the moment) and completed | `ManagementWebhookTests` |
| `message_template_components_update` | `TemplateComponentsChanged` | header, body, footer, URL and phone buttons; other button types by name | `ManagementWebhookTests` |
| `phone_number_quality_update` | `PhoneNumberQualityChanged` | `current_limit` and its replacement | `PhoneNumberWebhookTests` |
| `phone_number_name_update` | `PhoneNumberNameChanged` | | `PhoneNumberWebhookTests` |
| `account_update` | `AccountUpdated` | eleven `event` values typed, `MM_LITE_TERMS_SIGNED` among them; ban, violation and restriction info; the account from `waba_info`, which routing uses too; the rest as `Unknown` with the body | `AccountWebhookTests`, `MultiTenantWebhookTests`, `WebhookRoutingTests` |
| `account_alerts` | `AccountAlert` | nested `alert_info` and the flat form; six alert types | `ManagementWebhookTests`, `WebhookCoverageTests` |
| `business_capability_update` | `BusinessCapabilityChanged` | tier name and the retired number | `ManagementWebhookTests` |
| `security` | `PhoneNumberSecurityChanged` | three events, requester | `ManagementWebhookTests` |
| `flows` | `FlowStatusChanged`, `FlowAlert` | four alert kinds | `FlowWebhookTests` |
| anything else, or a known field this library could not read | `UnknownEvent` with the `value` | | `WebhookCoverageTests` |

Every enum on every event keeps the raw string beside it, so a value Meta adds is `Unknown`
and still readable.

## Not covered

Confirmed by reading this repository, not by reading Meta's roadmap. Priority is a suggested
order for the next release, not a promise.

| Priority | Area | What is missing |
|---|---|---|
| 3 | Catalog management | Creating a catalog, filling it and connecting it to an account. Commerce Manager and the Marketing API do that; it is not needed to send products. |
| 1 | Carousel, product and limited-time-offer templates | Creating, reading and sending them, and keeping their components intact through read and update. |
| 2 | Usernames | Asking a customer for their number (the `REQUEST_CONTACT_INFO` template button and interactive message, and the `origin` of the contact that comes back), the contact book, managing the business's own username and its `business_username_updates` webhook field. |
| 2 | QR codes and short links | `GET/POST/DELETE /{phone}/message_qrdls`. |
| 2 | Conversational components | Welcome message, commands and ice-breakers on `/{phone}/conversational_automation`. |
| 2 | Blocking users | `/{phone}/block_users`. Recent and still moving. |
| 3 | Account billing and health | The billing fields of `GET /{waba}`, and `health_status` on an account or a template. |
| 3 | WhatsApp accounts | The ids and the webhook topic of the new account model, which Meta has not released. |
| 3 | Direct Send, Conversation Routing | Not looked into. |
| 3 | Marketing Messages API extras | Max price (`optimization_spec`, the per-message multiplier, reach estimates), the partner Intent API. |
| 3 | Marketing Messages API optimization features | Audiences (customer bases, subscriber lists), optimized templates that Meta sends on the business's behalf, the `context` object on their status webhooks, and the `DELIVERY_PAUSED` template event (arrives as `TemplateStatusChanged` with an unknown status). Enabled by Meta per business on request. |
| 2 | Template library and archiving | Contracts to be checked against the current reference before anything is typed. |
| 3 | Calling | Its own permissions, signalling, error codes and the `calls` webhook field. A package of its own. |
| 3 | Partner and coexistence surfaces | Embedded Signup, credit lines, `partner_solutions`, `history`, `smb_app_state_sync`, `smb_message_echoes`. Need advanced access granted to an approved Solution Partner. |
| 3 | Webhook fields not typed | `account_review_update`, `automatic_events`, `calls`, `payment_configuration_update` and the partner fields above arrive as `UnknownEvent`. |
| 3 | Groups | Creating and managing groups, sending to one, the participant on a group's statuses, and the four `group_*` webhook fields. Open to Official Business Accounts only. Messages received from a group are read, with `GroupId`. |
