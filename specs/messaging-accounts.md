# Spec: Meta's new account model, webhook overrides, health and account details

Status: agreed. Branch: `feature/messaging-accounts` off `develop`. Target release: 0.9.0.

## Why

Since September 2026 Meta splits the WhatsApp Business Account in two: a WhatsApp account that
holds the phone number, and a Messaging account that holds templates, billing and webhook
subscriptions. The Messaging account keeps the old account id. One number can now belong to
several Messaging accounts, which this library was not written for:

- A send cannot say which Messaging account pays. When the token reaches several, Meta may
  bill the wrong one or refuse the message. From the first half of 2027 the newest Messages API
  version requires the parameter in that case, and from the first half of 2028 every version.
- `OptionsWebhookTenantResolver` assumes a number names exactly one tenant and returns the
  first. Two tenants sharing a number on different Meta apps get the wrong app secret, so the
  genuine deliveries of one of them are refused with a 403.

Two faults found on the way:

- A message sent to a group reads as a private one. `group_id` is dropped, and answering
  `From` writes to the participant privately.
- `SubscribeAsync` is documented as harmless to repeat. Subscribing without parameters removes
  the account's alternate callback URL.

And three small gaps next to them: setting those callback URLs, asking whether a number can
send, and reading the account itself.

## Sources

Checked on 2026-12-22. Paths are under
`developers.facebook.com/documentation/business-messaging/whatsapp/`.

- Account model and its timeline: `account-model-evolution`
- `messaging_account_id`: `account-model-evolution/messaging`
- Webhook overrides: `webhooks/override`
- Health status: `support/health-status`
- Group messages and statuses: `webhooks/reference/messages/group`, `groups/groups-messaging`,
  `webhooks/reference/messages/status`
- Account fields: `reference/whatsapp-business-account/whatsapp-business-account-api`

## Out of scope

- The Groups API: sending to a group, managing one, its four webhook fields, and the
  per-participant part of group statuses. `MessageStatusChanged.RecipientId` already holds the
  group id for those.
- WhatsApp account ids and the `whatsapp_account` webhook topic. Meta has not released them.
- Graph API `v27.0` as the default. It came out on 2026-11-04, and its full changelog could not
  be read. Everything here works on `v26.0`; the move is a change of its own.
- `primary_funding_id` and the other billing fields. They are not in the account reference, and
  one field a token may not read fails the whole call. `Raw` can ask for them.
- `health_status` on templates and on the account. The phone number's answer already covers the
  account, the business portfolio and the app.

## 1. Which Messaging account pays

### Decision: a setting of its own

`MessagingAccountId`, optional, on `WhatsAppCredentials` and `WhatsAppOptions`.

- Set: every message of the tenant carries `messaging_account_id`.
- Not set, or blank: the request is what it is today.

It holds the same kind of id as `WhatsAppBusinessAccountId`, and is not taken from there. An
application that only sends may have a wrong account id configured without ever noticing, and an
update must not turn that into refused messages.

A tenant that alternates between accounts, one per currency for instance, is configured as
several tenants on one number.

### Where it goes

| Call | Carries it | Why |
|---|---|---|
| `POST /{phone}/messages`, every typed send | yes | documented |
| `POST /{phone}/messages`, read receipt | no | not a send, nothing to bill |
| `POST /{phone}/marketing_messages` | no | see below |
| `Raw` | no | the body is the caller's own |

Meta documents the parameter for the Messages API. The reference of `/marketing_messages` does
not list it and says no other property is allowed. The remarks of `SendMarketingTemplateAsync`
say so, because a tenant with several accounts cannot choose one there.

`ToString()` of the credentials prints it, like the other ids. Pacing does not change: Meta
keeps throughput on the phone number, and the budgets are keyed by it already.

## 2. Tenants that share a number

`OptionsWebhookTenantResolver` matches in this order:

1. the number **and** the account, where a tenant's account is its `MessagingAccountId` or its
   `WhatsAppBusinessAccountId`;
2. the number alone, for a tenant configured without an account id;
3. the account alone, for account-level deliveries. This also accepts either setting.

Step 2 prefers a tenant with no account id over one whose id is different, and falls back to the
first match as today. So nothing changes for a configuration where each number has one tenant,
even when its account id is wrong.

When one tenant matches by `MessagingAccountId` and another by `WhatsAppBusinessAccountId`, the
first wins.

The endpoint needs a change too. After parsing, it looks every event's number up on its own to
catch an event for a tenant on another app, and on a shared number that finds the wrong tenant.
It now asks with the number and the account together first, and accepts the answer only when that
tenant has the verified secret **and** is configured with this number: in the credentials of a
custom provider, or in the options otherwise, which need no access token to receive. The second condition is
for custom resolvers that go by the account: the account on the entry is whatever the signer
wrote.

`IWhatsAppWebhookTenantResolver` does not change; its remarks and `docs/webhooks.md` say that a
custom resolver has to look at both values once a number can be shared. Events keep carrying
`BusinessAccountId`, which is how a handler tells the accounts apart.

## 3. Group messages

### Decision: a property

```csharp
// IncomingMessage
/// The group the message was sent to, or null for a private one.
public string? GroupId { get; init; }
```

Handlers go on receiving both kinds. Only a business that created a group through the Groups API
gets group messages, so none appear unexpectedly. The remarks say that `From` is the participant,
and that a reply to `From` is private. It is set for every message type, `UnsupportedMessage` and
`UnknownMessage` included.

## 4. Callback URLs

```csharp
// IWhatsAppAccountApi, beside the existing SubscribeAsync()
Task SubscribeAsync(Uri callbackUrl, string verifyToken, CancellationToken cancellationToken = default);

// SubscribedApp
public Uri? OverrideCallbackUrl { get; init; }

// IPhoneNumbersApi
Task<WebhookCallbacks> GetWebhookCallbacksAsync(
    string? phoneNumberId = null, CancellationToken cancellationToken = default);
Task SetWebhookOverrideAsync(
    Uri callbackUrl, string verifyToken, string? phoneNumberId = null,
    CancellationToken cancellationToken = default);
Task RemoveWebhookOverrideAsync(
    string? phoneNumberId = null, CancellationToken cancellationToken = default);

public sealed record WebhookCallbacks
{
    public Uri? PhoneNumber { get; init; }
    public Uri? BusinessAccount { get; init; }
    public Uri? Application { get; init; }
}
```

### Decision: `SubscribeAsync()` keeps its behaviour

It stays one request, and its documentation says what it does: a call without parameters sends
the account's webhooks back to the app's own URL. That is also the only way to remove the
account's override. `GetSubscribedAppsAsync` shows whether there is one.

### Wire

| Call | Request |
|---|---|
| Account, set | `POST /{waba}/subscribed_apps` with `override_callback_uri`, `verify_token` |
| Number, set | `POST /{phone}` with `webhook_configuration` holding the same two |
| Number, remove | `POST /{phone}` with `webhook_configuration.override_callback_uri` set to `""` |
| Number, read | `GET /{phone}?fields=webhook_configuration` |

### Rules

- The URL must be absolute, `https`, and at most 200 characters, and the token must not be
  blank. Anything else is an `ArgumentException` before the call.
- Meta checks the URL with a `GET` while the call runs, so the endpoint has to be up already and
  its `WebhookVerifyToken` has to match.
- The documentation says which fields an override does not cover: template and account events
  always go to the app's own URL.

## 5. Can this number send

```csharp
// IPhoneNumbersApi
Task<MessagingHealth> GetHealthAsync(
    string? phoneNumberId = null, CancellationToken cancellationToken = default);
```

`GET /{phone}?fields=health_status`. A separate call, so `GetAsync` and `ListAsync` do not grow.

### Decision: one set of types

Flows already read the same answer. Their types get a general name and serve both:

| Now, in `Wapper.Flows` | Becomes, in `Wapper` |
|---|---|
| `FlowHealth` | `MessagingHealth` |
| `FlowHealthEntity` | `MessagingHealthEntity` |
| `FlowHealthError` | `MessagingHealthError` |
| `MessagingAvailability` | `MessagingAvailability` |

`Flow.Health` keeps its name, and the properties keep theirs. Breaking for code that writes the
old type names. `can_receive_call_sip` is not read: it belongs to calling.

## 6. The account itself

```csharp
// IWhatsAppAccountApi
Task<WhatsAppAccount> GetAsync(CancellationToken cancellationToken = default);
```

`GET /{waba}?fields=…` with the nine documented fields: `Id`, `Name`, `TimeZoneId`,
`MessageTemplateNamespace`, `ReviewStatus`, `BusinessVerificationStatus`, `Country`,
`OwnershipType`, `PrimaryBusinessLocation`. The three statuses are enums with `Unknown` and the
raw string beside them, as everywhere else. `TimeZoneId` is Meta's own numeric id, not an IANA
name.

## 7. Documentation only

Meta is retiring the two-step PIN for eligible numbers. `RegisterAsync` still has to send one,
and `SetTwoStepPinAsync` may have nothing to set. The remarks of both say so.

## Compatibility

For the changelog:

- **Breaking:** `FlowHealth`, `FlowHealthEntity` and `FlowHealthError` are renamed, and they and
  `MessagingAvailability` move to the `Wapper` namespace.
- An implementer of `IWhatsAppAccountApi` has two more methods, and one of `IPhoneNumbersApi`
  has four.
- Requests do not change for anyone who does not set `MessagingAccountId`.

## Tests

- Sending: the id is in the body when set, absent when unset or blank, absent from a read receipt
  and from `/marketing_messages`; it survives `OptionsCredentialsProvider`.
- Routing: two tenants on one number with different accounts and secrets each verify their own
  delivery; `MessagingAccountId` matches as well; a single tenant with a wrong account id is still
  found; a tenant without an account id is preferred over one with a different id.
- Groups: `GroupId` on a text and on an unsupported message, null on a private one.
- Callbacks: the bodies of the three writes, the empty string on removal, the read with and
  without the account's URL, and each refused argument.
- Health: available, limited with `additional_info`, blocked with `errors`; the existing Flow
  tests pass under the new names.
- Account: every field, and an unknown status that keeps its raw string.

## Unconfirmed

Nothing here has run against a live account. To check when there is one:

1. Whether `/marketing_messages` accepts `messaging_account_id` after all.
2. Whether a message to a shared number is delivered once per Messaging account when one app is
   subscribed to several. Handlers must be idempotent anyway, and the message id is the same.
3. The error Meta returns when the parameter is missing or names a foreign account. No code is
   documented, so none is added to `WhatsAppErrorCodes`.

## Implementation order

One commit each, tests with the change.

1. `docs(specs)`: this file.
2. `fix(webhooks)`: `GroupId` on incoming messages.
3. `feat(messages)`: `MessagingAccountId` in options, credentials and sends.
4. `fix(webhooks)`: tenants that share a number. Needs step 3.
5. `feat(webhooks)`: callback URLs for an account and a number, and the `SubscribeAsync` remarks.
6. `refactor(flows)!`: general health types.
7. `feat(phonenumbers)`: `GetHealthAsync`. Needs step 6.
8. `feat(accounts)`: `GetAsync`.
9. `docs`: configuration, webhooks, coverage, the PIN remarks, the changelog. Coverage also
   corrects the Groups row: the API is confirmed, and open to Official Business Accounts.
