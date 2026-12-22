# Spec: Flow buttons in templates, document file names, voice messages

Status: agreed. Branch: `feature/flow-template-buttons` off
`feature/business-scoped-user-ids`, because both change `IMessagesApi`, `MessagePayloads`,
the coverage table and the `Unreleased` section of the changelog. It merges after that branch.

## Why

- A Flow can only be sent as a message of its own (`SendFlowAsync`), which Meta allows inside
  the 24-hour customer service window. A template with a FLOW button is the only way to offer
  a form outside it. Today such a template reads as `TemplateButtonKind.Unknown`, cannot be
  created or updated, and cannot be sent through the typed API.
- A document in a template header or an interactive header goes out without a name.
  `SendDocumentAsync` has had one all along.
- `SendAudioAsync` cannot mark audio as a voice message.

## Sources

Checked on 2026-12-22. Paths are under
`developers.facebook.com/documentation/business-messaging/whatsapp/`.

- Send a Flow message (create, send, defaults): `flows/guides/sendingaflow`
- Flows templates (create, `navigate_screen`): `flows/guides/flows-templates`
- Message Template API reference (button fields on read):
  `reference/whatsapp-business-account/message-template-api`
- Graph API reference, `message_templates` (`flow_id` as `int64`, `flow_action` in upper case):
  `developers.facebook.com/docs/graph-api/reference/whats-app-business-account/message_templates`
- Audio messages (`voice`): `messages/audio-messages`
- Media message templates, On-Premises API (`filename` in a template header):
  `developers.facebook.com/docs/whatsapp/api/messages/message-templates/media-message-templates`

## Out of scope

- Catalogue, multi-product, carousel and `REQUEST_CONTACT_INFO` buttons.
- The button's `icon`, and any other field the pages above do not document.
- Checking Flow JSON. `Flows.CreateAsync` returns Meta's own list of problems.
- Checking that a voice file is Ogg with Opus: the send sees a media id or a link, not the file.
- A `SendFlowAsync` change, and a helper like `QuickReplyIndexes` for Flow buttons.

## 1. Creating and reading

### Decision: one method per way of naming the Flow

Meta takes exactly one of `flow_id`, `flow_name` and `flow_json`. Three methods make naming two
of them, or none, impossible to write. The passcode buttons are split the same way.

```csharp
namespace Wapper.Templates;

public enum TemplateButtonKind { /* existing values */, Flow }   // appended last

public sealed record TemplateButton
{
    public TemplateFlow? Flow { get; init; }

    public static TemplateButton FlowById(
        string text, string flowId, string? screen = null, FlowAction action = FlowAction.Navigate);

    public static TemplateButton FlowByName(
        string text, string flowName, string? screen = null, FlowAction action = FlowAction.Navigate);

    public static TemplateButton FlowFromJson(
        string text, string flowJson, string? screen = null, FlowAction action = FlowAction.Navigate);
}

public sealed record TemplateFlow          // internal constructor
{
    public string? Id { get; init; }       // the only one of the three Meta stores
    public string? Name { get; init; }
    public string? Json { get; init; }
    public FlowAction? Action { get; init; }   // null when Meta sent none or an unknown one
    public string? RawAction { get; init; }
    public string? Screen { get; init; }
}
```

`FlowAction` is the existing `Wapper.Messages.FlowAction`.

### Rules

- `Navigate` without a `screen`, and `DataExchange` with one, throw `ArgumentException`, as
  `FlowMessage` does. Meta's pages disagree on whether the screen is required; requiring it is
  right under either.
- These checks live in the three methods, not in the mapping. A template read from Meta without
  a screen can still be updated.
- An update writes `flow_id` when there is one, otherwise `flow_name`, otherwise `flow_json`,
  never more than one, and is refused when there is none. `flow_action` goes out only when it is known; an unknown `RawAction`
  refuses the update rather than being dropped.

### Wire

```json
{"type": "FLOW", "text": "Book", "flow_id": "123",
 "flow_action": "navigate", "navigate_screen": "BOOK"}
```

- `navigate_screen` is the name. One page spells it `nagivate_screen`; the reference and
  Meta's own examples do not.
- `flow_id` is read as a string or a number. The references disagree, and a string property
  meeting a number would fail the whole template listing. It is written as a string.
- `flow_action` is read in any case and written in lower case.

## 2. Sending

```csharp
TemplateComponent.FlowButton(int index, string flowToken, string? dataJson = null)
TemplateParameter.FromFlow(string flowToken, string? dataJson = null)
    // new properties: FlowToken, FlowDataJson
```

```json
{"type": "button", "sub_type": "flow", "index": "0", "parameters": [
  {"type": "action", "action": {"flow_token": "booking:42", "flow_action_data": {"seats": 4}}}]}
```

- `flowToken` is required, as in `FlowMessage`. Meta's default is the literal `unused` in every
  reply, which makes the replies to a broadcast impossible to tell apart.
- `dataJson` goes through the same check as `FlowMessage.DataJson`: a non-empty JSON object, or
  `ArgumentException`. It is left out when unset.
- `SendMarketingTemplateAsync` takes the same `TemplateMessage` and needs nothing of its own.

### `Template.Validate`

- A Flow button takes `sub_type` `flow` and exactly one value, of type `action`.
- A button with `data_exchange` takes no `flow_action_data`: Meta refuses it with `131009`,
  "Unexpected key" (a developer's report). Only `Validate` can tell, since the message does not
  carry the button's action.
- The message must fill it. Meta refuses a send without the component with `131008`, "Please
  specify a flow button component within template['components']" (developer reports; the guide
  only says the fields inside it are optional).

## 3. File names

```csharp
TemplateParameter.FromDocument(MediaSource media, string? name = null, string? fileName = null)
InteractiveHeader.FromDocument(MediaSource media, string? fileName = null)
```

Each type gains a read-only-from-outside `FileName`, sent as `document.filename`. In
`TemplateParameter`, `name` stays the placeholder name and the comment says so, since the two
are easy to confuse.

## 4. Voice messages

```csharp
// beside the existing method, which does not change
Task<SentMessage> SendAudioAsync(
    string to, MediaSource media, bool voice, string? replyToMessageId = null,
    string? callbackData = null, CancellationToken cancellationToken = default);
```

An overload rather than a parameter: a parameter would break calls that pass the cancellation
token by position, and every assembly already compiled against the method.

`voice: true` sends `"voice": true`; otherwise the field is left out, so existing sends do not
change. The comment states Meta's requirements: Ogg with Opus, mono, and 512 KB or less for the
play icon.

## Compatibility

For the changelog:

- An implementer of `IMessagesApi` has to add the `SendAudioAsync` overload.
- Both `FromDocument` methods: an assembly compiled against the previous version has to be
  rebuilt.
- A FLOW button now reads as `TemplateButtonKind.Flow` instead of `Unknown`.

## Tests

- Create: the payload of each of the three methods; navigate without a screen and data exchange
  with one are refused.
- Read: `flow_id` as a string and as a number; `NAVIGATE` in upper case; no action; an unknown
  action. A template read this way updates with the same button.
- Send: with and without data; empty and malformed `dataJson` refused; the token required.
- Validate: button filled, missing, of the wrong kind.
- File name in both headers, and absent when unset.
- Audio with and without `voice`.

## Documentation

`docs/templates.md` (creating), `docs/flows.md` (sending from a template), `docs/sending.md`
(file name, voice), `docs/coverage.md`, `CHANGELOG.md`.

## Implementation order

Each step is one commit that builds with no warnings and passes the tests. A step writes its
tests first, except where it only adds a property.

1. `docs(specs): flow buttons in templates, document file names, voice messages`
2. `feat(messages): file names on documents in headers`
   - `Messages/Template.cs`, `Messages/Interactive.cs`: `fileName` and `FileName`.
   - `MessageMapping.cs`: pass it to the existing `MediaSource.ToPayload(caption, fileName)`.
   - Tests in `MessagesApiTests`.
3. `feat(messages): voice messages`
   - `IMessagesApi.cs`, `MessagesApi.cs`: the overload with `voice`.
   - `MessagePayloads.cs`: `MediaPayload.Voice`, a `bool?` left out when null.
   - Tests in `MessagesApiTests`.
4. `feat(templates): create and read flow buttons`
   - `Templates/Template.cs`: `TemplateButtonKind.Flow`, `TemplateFlow`, the three methods.
   - `TemplatePayloads.cs`: five fields on `TemplateButtonDefinitionPayload`, and a converter
     for `flow_id` beside `TemplateButtonExampleConverter`.
   - `TemplateMapping.cs`: both `ToPayload` and `ToButton`.
   - Tests in `TemplatesApiTests`, the numeric `flow_id` inside a listing among them.
5. `feat(messages): send templates with a flow button`
   - `Messages/Template.cs`: `FlowButton`, `FromFlow` and their two properties.
   - `MessagePayloads.cs`: the `action` object. `MessageMapping.cs`: map it, and reuse
     `ParseData` with wording that fits both callers.
   - `TemplateValidation.cs`: the accepted sub type, one value, required, the name in messages.
   - Tests in `MessagesApiTests` and `TemplateValidationTests`. After step 4, because
     `Validate` needs the new kind.
6. `docs: flow buttons in templates, file names and voice messages`
   - The files listed under [Documentation](#documentation).

Then the whole check: a clean build, every test in `Wapper.Tests`, the AOT smoke sample,
`git diff --check`, and a read of the full diff against this spec.

Nothing is pushed without the owner's go-ahead. The merge order into `develop` is
`fix/external-review-findings`, `feature/business-scoped-user-ids`, then this branch.

## Live check

Run by the owner before the release, if an account has a template with a FLOW button. It only
reads, and settles the shape of `flow_id` and `flow_action`:

```powershell
curl.exe -s "https://graph.facebook.com/v26.0/$env:WABA_ID/message_templates?fields=id,name,status,components&limit=100" -H "Authorization: Bearer $env:WA_TOKEN"
```

## Unconfirmed

No live account was used. Worth checking on one before release:

- `filename` in an interactive document header. Meta's reference types it as the same media
  object as elsewhere but does not show the field there.
- Whether `flow_id` really arrives as a number, and in which case `flow_action` does.
- How errors in `flow_json` are reported when a template is created with it.
- `flow_action_payload.data` in `SendFlowAsync`: the guide now describes it as a JSON object
  serialized as a string, and the library sends an object. Not changed here.
