using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Wapper.Flows;
using Wapper.Internal;
using Wapper.Messages;
using Wapper.PhoneNumbers;
using Wapper.Templates;

namespace Wapper.Webhooks;

/// <summary>
/// Turns a webhook delivery into typed events.
/// </summary>
/// <remarks>
/// One delivery can carry several events, for more than one phone number, so the result is
/// a list rather than a single item.
/// </remarks>
public static class WhatsAppWebhookParser
{
    /// <summary>
    /// How many accounts and numbers one delivery may name before it is refused outright.
    /// </summary>
    /// <remarks>
    /// Meta sends one entry, occasionally a handful. The cap is on the routing scan, which
    /// runs before the signature has been checked and therefore on anything at all.
    /// </remarks>
    private const int MaxOrigins = 64;

    /// <summary>Nesting the routing scan will follow. A delivery is six deep.</summary>
    private const int MaxScanDepth = 32;

    /// <summary>
    /// How long a routing identifier may be before the scan stops believing it.
    /// </summary>
    /// <remarks>
    /// A phone number id and a business account id are fifteen digits. The cap is what keeps
    /// a crafted body — this runs before the signature has been checked — from turning a
    /// routing field into a megabyte of string, and the log line that names it into a
    /// megabyte of somebody else's text.
    /// </remarks>
    private const int MaxIdLength = 128;

    /// <summary>Parses a webhook body.</summary>
    /// <param name="json">The raw body, exactly as it arrived.</param>
    /// <returns>The events it carried, in the order they appeared.</returns>
    /// <exception cref="WhatsAppException">The body is not a webhook delivery.</exception>
    public static IReadOnlyList<WhatsAppEvent> Parse(ReadOnlySpan<byte> json)
    {
        WebhookPayload? payload;

        try
        {
            payload = JsonSerializer.Deserialize(json, WhatsAppJsonContext.Default.WebhookPayload);
        }
        catch (JsonException exception)
        {
            throw new WhatsAppException("The webhook body is not valid JSON.", exception);
        }

        if (payload?.Entry is null)
        {
            throw new WhatsAppException(
                "The webhook body has no entries, so it is not a Cloud API delivery.");
        }

        var events = new List<WhatsAppEvent>();

        try
        {
            foreach (var entry in payload.Entry)
            {
                // The only timestamp an account-level change carries. Messages and statuses
                // bring their own and use this one merely as a fallback.
                var entryTime = FromUnixSeconds(entry.Time) ?? default;

                foreach (var change in entry.Changes ?? [])
                {
                    var account = entry.Id ?? string.Empty;

                    try
                    {
                        Collect(change.Field, change.Value, account, entryTime, events);
                    }
                    catch (Exception exception) when (change is not null && exception is not WhatsAppException)
                    {
                        // It bound, and then something inside was not there. Reported with its
                        // body like any other unreadable change, beside the events already read
                        // from it and the changes around it.
                        events.Add(Unreadable(change.Field, change.Value, account, entryTime));
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not WhatsAppException)
        {
            // A null where an object was expected: the JSON was valid but not shaped as a
            // delivery. Reported like any other unreadable body, so the endpoint hands it to
            // the unparsed-webhook handler instead of answering 500 and having Meta repeat it
            // for a week.
            throw new WhatsAppException("The webhook body is not shaped as a Cloud API delivery.", exception);
        }

        return events;
    }

    /// <inheritdoc cref="Parse(ReadOnlySpan{byte})" />
    public static IReadOnlyList<WhatsAppEvent> Parse(string json) =>
        Parse(System.Text.Encoding.UTF8.GetBytes(json));

    /// <summary>
    /// Reads only the fields that say which account and number a delivery is about, without
    /// trusting anything else in it.
    /// </summary>
    /// <param name="json">The raw body, exactly as it arrived.</param>
    /// <returns>
    /// One entry per business account named in the body, and one per phone number named
    /// within it. Empty when the body is not a delivery, or names nothing.
    /// </returns>
    /// <remarks>
    /// <para>
    /// For choosing which app secret to check the signature against, which is a chicken and
    /// egg: the body says which tenant it is for, and the body is not to be believed until
    /// the signature has been checked. This is the smallest way out of it — a forward-only
    /// scan that reads two property names and copies their values, allocating nothing else
    /// and building no object graph.
    /// </para>
    /// <para>
    /// Safe to run on an unverified body because of what is done with the result: it selects
    /// a secret, and the signature still has to verify against it. A forged or unknown
    /// identifier can therefore only ever cause a refusal, never an acceptance.
    /// </para>
    /// <para>
    /// The scan is a heuristic for picking the secret, not a statement of whom the events
    /// belong to: a forward scan cannot mirror the parser exactly, and on an entry carrying
    /// <c>waba_info</c> it deliberately routes by that account instead of the entry. A host
    /// with tenants on several apps therefore also has to check, once the body is parsed, that
    /// no event names a tenant on another secret — as <c>MapWhatsAppWebhookForTenants</c> does.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<WhatsAppWebhookOrigin> ReadOrigins(ReadOnlySpan<byte> json)
    {
        var origins = new List<WhatsAppWebhookOrigin>();
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = MaxScanDepth });

        // Depth of an entry object, once the `entry` array has been found. Below that the
        // scan is looking for one property name and nothing else.
        var entryDepth = -1;
        var businessAccountId = string.Empty;
        var numbers = new List<string>();

        // The accounts named in waba_info, and the depth of the waba_info object being read.
        // On MM_LITE_TERMS_SIGNED and the partner events the entry id is a business portfolio,
        // not an account any tenant is configured with; the account is named here instead.
        var accounts = new List<string>();
        var wabaInfoDepth = -1;

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject
                    && entryDepth >= 0
                    && reader.CurrentDepth == entryDepth)
                {
                    if (accounts.Count == 0)
                    {
                        Flush(origins, businessAccountId, numbers);
                    }

                    foreach (var account in accounts)
                    {
                        Flush(origins, account, numbers);
                    }

                    businessAccountId = string.Empty;
                    numbers.Clear();
                    accounts.Clear();

                    if (origins.Count > MaxOrigins)
                    {
                        return [];
                    }

                    continue;
                }

                if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == wabaInfoDepth)
                {
                    wabaInfoDepth = -1;
                    continue;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                if (entryDepth < 0)
                {
                    // On the root object only: an "entry" nested in some other property
                    // would otherwise be taken for the real one and hide it from the scan.
                    if (reader.CurrentDepth == 1
                        && reader.ValueTextEquals("entry"u8)
                        && reader.Read()
                        && reader.TokenType == JsonTokenType.StartArray)
                    {
                        entryDepth = reader.CurrentDepth + 1;
                    }

                    continue;
                }

                if (reader.CurrentDepth == entryDepth + 1 && reader.ValueTextEquals("id"u8))
                {
                    businessAccountId = Value(ref reader) ?? string.Empty;
                }
                // Each branch below that reads ahead consumes the value in its body, never in
                // its condition: a condition that moved the reader and then failed would hand
                // the next branch a value token instead of a property name — which throws on a
                // number, and on a string that reads "phone_number_id" hides the number after
                // it from this scan while the parser still sees it.
                else if (reader.ValueTextEquals("waba_info"u8))
                {
                    if (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
                    {
                        wabaInfoDepth = reader.CurrentDepth;
                    }
                }
                else if (wabaInfoDepth >= 0
                    && reader.CurrentDepth == wabaInfoDepth + 1
                    && reader.ValueTextEquals("waba_id"u8))
                {
                    if (Value(ref reader) is { Length: > 0 } account
                        && !accounts.Contains(account, StringComparer.Ordinal))
                    {
                        // Capped like the numbers: a delivery naming this many is not Meta's.
                        if (accounts.Count == MaxOrigins)
                        {
                            return [];
                        }

                        accounts.Add(account);
                    }
                }
                else if (reader.ValueTextEquals("phone_number_id"u8)
                    && Value(ref reader) is { Length: > 0 } number
                    && !numbers.Contains(number, StringComparer.Ordinal))
                {
                    // A delivery naming this many numbers is not one Meta sent. Refusing to
                    // grow the list keeps a crafted body from costing more than it should.
                    if (numbers.Count == MaxOrigins)
                    {
                        return [];
                    }

                    numbers.Add(number);
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON, or truncated. Nothing to route by; the caller refuses the delivery.
            return [];
        }

        return origins;
    }

    /// <summary>
    /// A key for the delivery, for recognising one Meta has sent before.
    /// </summary>
    /// <param name="json">The raw body, exactly as it arrived.</param>
    /// <returns>The SHA-256 of the body, as lower-case hex.</returns>
    /// <remarks>
    /// <para>
    /// A key for the delivery as a whole — an audit log of what Meta sent, say. It is not a
    /// key for the events inside it: one delivery carries several, Meta may send the same
    /// event again in a different delivery, and dropping a repeated delivery is not the
    /// same as having handled it. For deduplicating what a handler does, key on the event
    /// — a message's id, or a status's message id together with the status — and keep
    /// whether it was processed as a fact of its own. The webhooks guide shows the shape.
    /// </para>
    /// <para>
    /// Taken over the bytes as they arrived, so it has to be computed before anything
    /// re-serializes them: a reordered or reindented body is a different key.
    /// </para>
    /// </remarks>
    public static string DeliveryKey(ReadOnlySpan<byte> json)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(json, digest);

        // Lower case because that is what every digest in the ecosystem is written in,
        // Meta's own signature header included, so a key is comparable to one written by
        // hand.
        return Convert.ToHexStringLower(digest);
    }

    /// <inheritdoc cref="DeliveryKey(ReadOnlySpan{byte})" />
    public static string DeliveryKey(string json) =>
        DeliveryKey(System.Text.Encoding.UTF8.GetBytes(json));

    /// <summary>Records what one entry named, however its properties were ordered.</summary>
    private static void Flush(
        List<WhatsAppWebhookOrigin> origins,
        string businessAccountId,
        List<string> numbers)
    {
        if (numbers.Count == 0)
        {
            // An account-level delivery — a template verdict, an account update — names no
            // number at all, only the account it belongs to.
            origins.Add(new WhatsAppWebhookOrigin(null, businessAccountId));
            return;
        }

        foreach (var number in numbers)
        {
            origins.Add(new WhatsAppWebhookOrigin(number, businessAccountId));
        }
    }

    /// <summary>
    /// Reads the string value of the property the reader is on, or nothing when it is longer
    /// than any identifier Meta issues.
    /// </summary>
    private static string? Value(ref Utf8JsonReader reader)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
        {
            return null;
        }

        // Measured before it is materialized, so an oversized one is never allocated. This is
        // the escaped length, which is never shorter than the string it decodes to.
        var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;

        return length <= MaxIdLength ? reader.GetString() : null;
    }

    private static void Collect(
        string? field,
        JsonElement value,
        string businessAccountId,
        DateTimeOffset entryTime,
        List<WhatsAppEvent> events)
    {
        var before = events.Count;

        // Template, phone number, account and Flow events belong to the account rather than
        // to a number and carry no metadata at all, so they are read before a phone number is
        // insisted on.
        switch (field)
        {
            case "message_template_status_update" when Bind(value) is { } status:
                events.Add(ToStatusChange(status, businessAccountId, entryTime));
                break;

            case "message_template_quality_update" when Bind(value) is { } quality:
                events.Add(ToQualityChange(quality, businessAccountId, entryTime));
                break;

            case "phone_number_quality_update" when Bind(value) is { } numberQuality:
                events.Add(ToPhoneNumberQualityChange(numberQuality, businessAccountId, entryTime));
                break;

            case "phone_number_name_update" when Bind(value) is { } name:
                events.Add(ToPhoneNumberNameChange(name, businessAccountId, entryTime));
                break;

            case "account_update" when Bind(value) is { } account:
                events.Add(ToAccountUpdate(account, value, businessAccountId, entryTime));
                break;

            case "account_alerts" when Bind(value) is { } alert:
                events.Add(ToAccountAlert(alert, businessAccountId, entryTime));
                break;

            case "business_capability_update" when Bind(value) is { } capability:
                events.Add(ToCapabilityChange(capability, businessAccountId, entryTime));
                break;

            case "security" when Bind(value) is { } security:
                events.Add(ToSecurityChange(security, businessAccountId, entryTime));
                break;

            case "template_category_update" when Bind(value) is { } category:
                events.Add(ToCategoryChange(category, businessAccountId, entryTime));
                break;

            case "message_template_components_update" when Bind(value) is { } components:
                events.Add(ToComponentsChange(components, businessAccountId, entryTime));
                break;

            // One field carries both the status changes and the monitoring alerts, told apart
            // by `event`.
            case "flows" when Bind(value) is { } flow:
                events.Add(flow.Event == "FLOW_STATUS_CHANGE"
                    ? ToFlowStatusChange(flow, businessAccountId, entryTime)
                    : ToFlowAlert(flow, businessAccountId, entryTime));
                break;

            case "messages" when Bind(value) is { } messages:
                CollectMessages(messages, value, businessAccountId, entryTime, events);
                break;

            case "user_preferences" when Bind(value) is { } preferences:
                CollectPreferences(preferences, value, businessAccountId, entryTime, events);
                break;

            default:
                // Meta has more than twenty webhook fields and keeps adding to them. Dropping
                // one leaves no trace of a security alert or a capability being withdrawn, so
                // it is reported with the body it arrived in instead. A field this library
                // does know but could not read lands here too, for the same reason: the
                // alternative is silence.
                events.Add(Unreadable(field, value, businessAccountId, entryTime));
                break;
        }

        if (events.Count == before)
        {
            // The field bound cleanly and yielded nothing: a shape this library could read
            // but found no event in. Silence here is the worst of the failure modes, because
            // there is nowhere left to notice it, so it is reported like any other change
            // that could not be turned into an event.
            events.Add(Unreadable(field, value, businessAccountId, entryTime));
        }
    }

    /// <summary>
    /// Reports a change this library could not turn into an event, with the body it arrived
    /// in.
    /// </summary>
    private static UnknownEvent Unreadable(
        string? field,
        JsonElement value,
        string businessAccountId,
        DateTimeOffset entryTime,
        string? phoneNumberId = null,
        string? display = null) => new()
    {
        PhoneNumberId = phoneNumberId ?? string.Empty,
        BusinessAccountId = businessAccountId,
        DisplayPhoneNumber = display,
        Timestamp = entryTime,
        Field = field ?? string.Empty,
        Json = value.ValueKind == JsonValueKind.Undefined ? string.Empty : value.GetRawText(),
    };

    /// <summary>
    /// Binds the <c>value</c> object of a change this library has an event for.
    /// </summary>
    /// <remarks>
    /// Left as raw JSON until here so that a delivery on a field nobody handles costs one
    /// string rather than a walk over every property the messages webhook can carry.
    /// </remarks>
    private static WebhookValue? Bind(JsonElement value) =>
        Bind(value, WhatsAppJsonContext.Default.WebhookValue);

    /// <summary>
    /// Binds one object of the delivery, or nothing when it is not shaped as expected.
    /// </summary>
    /// <remarks>
    /// A field this library knows, shaped in a way it does not. Failing the whole delivery
    /// over it would cost the changes around it; the caller falls through to an event that
    /// keeps the body, so nothing is lost without trace.
    /// </remarks>
    private static T? Bind<T>(JsonElement value, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return value.Deserialize(typeInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void CollectPreferences(
        WebhookValue value,
        JsonElement raw,
        string businessAccountId,
        DateTimeOffset entryTime,
        List<WhatsAppEvent> events)
    {
        var phoneNumberId = value.Metadata?.PhoneNumberId ?? string.Empty;
        var display = value.Metadata?.DisplayPhoneNumber;

        // Meta sends this change two ways: an array of preferences, and — with no array at
        // all — one preference laid flat on `value` itself. Reading only the array loses an
        // opt-out silently, and the price of that is marketing messages to someone who asked
        // for none, which is a spam complaint and a quality rating.
        List<WebhookUserPreference> preferences = value.UserPreferences is { Count: > 0 } array
            ? array
            : [new WebhookUserPreference
            {
                WaId = value.WaId,
                UserId = value.UserId,
                ParentUserId = value.ParentUserId,
                Detail = value.Detail,
                Category = value.Category,
                Value = value.PreferenceValue,
                Timestamp = value.Timestamp,
            }];

        foreach (var preference in preferences)
        {
            if ((preference.WaId ?? preference.UserId ?? preference.ParentUserId) is not { } customer)
            {
                // Neither shape carried a customer. Reported rather than skipped: an opt-out
                // that goes missing costs sends to somebody who asked for none.
                events.Add(Unreadable("user_preferences", raw, businessAccountId, entryTime));
                continue;
            }

            events.Add(new MarketingPreferenceChanged
            {
                PhoneNumberId = phoneNumberId,
                BusinessAccountId = businessAccountId,
                DisplayPhoneNumber = display,
                Timestamp = FromUnixSeconds(preference.Timestamp) ?? entryTime,
                WhatsAppId = customer,
                UserId = preference.UserId,
                ParentUserId = preference.ParentUserId,
                Preference = preference.Value?.ToUpperInvariant() switch
                {
                    "STOP" => MarketingPreference.Stop,
                    "RESUME" => MarketingPreference.Resume,
                    _ => MarketingPreference.Unknown,
                },
                RawPreference = preference.Value,
                Category = preference.Category,
                Detail = preference.Detail,
            });
        }
    }

    private static void CollectMessages(
        WebhookValue value,
        JsonElement raw,
        string businessAccountId,
        DateTimeOffset entryTime,
        List<WhatsAppEvent> events)
    {
        // The phone number is the only identifier this payload carries, and without it there
        // is no saying which number an event belongs to. Meta always sends it, so this is a
        // shape nobody has seen — which is exactly why it is reported rather than dropped:
        // an incoming message vanishing is not something an application can find out about
        // any other way.
        var phoneNumberId = value.Metadata?.PhoneNumberId;
        if (string.IsNullOrEmpty(phoneNumberId))
        {
            events.Add(Unreadable("messages", raw, businessAccountId, entryTime));
            return;
        }

        var display = value.Metadata?.DisplayPhoneNumber;

        // Each item is bound on its own, so one Meta has reshaped costs that item alone. An
        // item that cannot be read at all, or reads as a message with no id or no sender, or
        // a status with no id or no recipient, is reported with its own body rather than
        // skipped — and with the number it arrived on, so it can still be routed.
        CollectItems(value.Messages, WhatsAppJsonContext.Default.WebhookMessage, (message, item) =>
            ToEvent(message, item, value, phoneNumberId, display, businessAccountId, entryTime));

        CollectItems(value.Statuses, WhatsAppJsonContext.Default.WebhookStatus, (status, _) =>
            ToEvent(status, phoneNumberId, display, businessAccountId, entryTime));

        CollectItems(value.UserActions, WhatsAppJsonContext.Default.WebhookUserAction, (action, _) =>
            ToEvent(action, phoneNumberId, display, businessAccountId, entryTime));

        foreach (var error in value.Errors ?? [])
        {
            events.Add(new WebhookError
            {
                PhoneNumberId = phoneNumberId,
                BusinessAccountId = businessAccountId,
                DisplayPhoneNumber = display,
                Timestamp = entryTime,
                Error = error.ToError(),
            });
        }

        void CollectItems<T>(
            List<JsonElement>? items,
            JsonTypeInfo<T> typeInfo,
            Func<T, JsonElement, WhatsAppEvent?> convert)
            where T : class
        {
            foreach (var item in items ?? [])
            {
                WhatsAppEvent? read = null;

                try
                {
                    read = Bind(item, typeInfo) is { } bound ? convert(bound, item) : null;
                }
                catch (Exception exception) when (exception is not WhatsAppException)
                {
                    // A null inside an item that bound. It costs this item its type, not the
                    // items beside it theirs.
                }

                events.Add(read ?? Unreadable("messages", item, businessAccountId, entryTime, phoneNumberId, display));
            }
        }
    }

    private static TemplateStatusChanged ToStatusChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        TemplateId = value.MessageTemplateId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        TemplateName = value.MessageTemplateName ?? string.Empty,
        TemplateLanguage = value.MessageTemplateLanguage ?? string.Empty,
        Status = TemplateMapping.ParseStatus(value.Event),
        RawEvent = value.Event,
        Reason = ParseReason(value.Reason),
        RawReason = value.Reason,
        // A rejection puts the part a human needs in `rejection_info`, not in `other_info`.
        // Reading only the latter leaves an operator with a bare INVALID_FORMAT and no idea
        // what to change — and when Meta fills in both, both are kept.
        Details = Join(
            value.OtherInfo?.Description ?? value.OtherInfo?.Title,
            value.RejectionInfo?.Reason),
        Recommendation = value.RejectionInfo?.Recommendation,
    };

    /// <summary>Both sentences when Meta sent both, either alone otherwise.</summary>
    private static string? Join(string? first, string? second) => (first, second) switch
    {
        (null or "", _) => second,
        (_, null or "") => first,
        _ when string.Equals(first, second, StringComparison.Ordinal) => first,
        _ => $"{first}\n{second}",
    };

    private static AccountUpdated ToAccountUpdate(
        WebhookValue value,
        JsonElement raw,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        // Sent as an object on some events and as a bare string on others; both forms are
        // live, and the string one is what Meta's own test delivery sends.
        var number = value.PhoneNumber;
        var nested = number.ValueKind == JsonValueKind.Object;
        var quality = nested ? Property(number, "quality_rating") : null;

        return new AccountUpdated
        {
            // The account the event is about. On MM_LITE_TERMS_SIGNED and the partner events
            // the entry is a business portfolio, and the account is named in waba_info.
            BusinessAccountId = Identifier(value.WabaInfo?.WabaId) ?? businessAccountId,
            EntryId = businessAccountId,
            OwnerBusinessId = Identifier(value.WabaInfo?.OwnerBusinessId),
            Timestamp = entryTime,
            Event = ParseAccountEvent(value.Event),
            RawEvent = value.Event,
            PhoneNumber = nested ? Property(number, "display_phone_number") : Text(number),
            QualityRating = PhoneNumberMapping.ParseQuality(quality),
            RawQualityRating = quality,
            CurrentLimit = PhoneNumberMapping.ParseTier(value.CurrentLimit),
            RawCurrentLimit = value.CurrentLimit,
            BanState = value.BanInfo?.WabaBanState,
            BanDate = value.BanInfo?.WabaBanDate,
            ViolationType = value.ViolationInfo?.ViolationType,
            Restrictions = [.. (value.RestrictionInfo ?? []).Select(restriction => new AccountRestriction
            {
                Type = restriction.RestrictionType,
                ExpiresAt = FromUnixSeconds(restriction.Expiration),
                Remediation = restriction.Remediation,
            })],
            Json = raw.GetRawText(),
        };
    }

    /// <summary>An identifier Meta writes as a string, accepted as a number too.</summary>
    private static string? Identifier(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String when value.Value.GetString() is { Length: > 0 } text => text,
        JsonValueKind.Number => value.Value.GetRawText(),
        _ => null,
    };

    /// <summary>Reads a string property, or nothing when it is absent or not a string.</summary>
    private static string? Property(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) ? Text(property) : null;

    /// <summary>Reads an element as a string, or nothing when it is not one.</summary>
    private static string? Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static AccountUpdateEvent ParseAccountEvent(string? name) => name?.ToUpperInvariant() switch
    {
        "VERIFIED_ACCOUNT" => AccountUpdateEvent.VerifiedAccount,
        "ACCOUNT_VIOLATION" => AccountUpdateEvent.AccountViolation,
        "ACCOUNT_RESTRICTION" => AccountUpdateEvent.AccountRestriction,
        "DISABLED_UPDATE" => AccountUpdateEvent.DisabledUpdate,
        "ACCOUNT_DELETED" => AccountUpdateEvent.AccountDeleted,
        "ACCOUNT_OFFBOARDED" => AccountUpdateEvent.AccountOffboarded,
        "ACCOUNT_RECONNECTED" => AccountUpdateEvent.AccountReconnected,
        "PHONE_NUMBER_QUALITY_UPDATE" => AccountUpdateEvent.PhoneNumberQualityUpdate,
        "PARTNER_ADDED" => AccountUpdateEvent.PartnerAdded,
        "PARTNER_REMOVED" => AccountUpdateEvent.PartnerRemoved,
        "MM_LITE_TERMS_SIGNED" => AccountUpdateEvent.MarketingMessagesTermsSigned,
        _ => AccountUpdateEvent.Unknown,
    };

    private static TemplateQualityChanged ToQualityChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        TemplateId = value.MessageTemplateId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        TemplateName = value.MessageTemplateName ?? string.Empty,
        TemplateLanguage = value.MessageTemplateLanguage ?? string.Empty,
        Previous = TemplateMapping.ParseQuality(value.PreviousQualityScore),
        RawPrevious = value.PreviousQualityScore,
        Current = TemplateMapping.ParseQuality(value.NewQualityScore),
        RawCurrent = value.NewQualityScore,
    };

    private static PhoneNumberQualityChanged ToPhoneNumberQualityChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        DisplayPhoneNumber = value.DisplayPhoneNumber,
        Event = ParsePhoneNumberEvent(value.Event),
        RawEvent = value.Event,
        PreviousLimit = PhoneNumberMapping.ParseTier(value.OldLimit),
        RawPreviousLimit = value.OldLimit,
        // `max_daily_conversations_per_business` replaced `current_limit`, which Meta retired
        // in February 2026. Older deliveries and some intermediaries still send the old one.
        CurrentLimit = PhoneNumberMapping.ParseTier(
            TierText(value.MaxDailyConversationsPerBusiness) ?? value.CurrentLimit),
        RawCurrentLimit = TierText(value.MaxDailyConversationsPerBusiness) ?? value.CurrentLimit,
    };

    /// <summary>
    /// A messaging limit as its tier name, whether Meta sent the name or — on webhook
    /// versions before v24.0 — the number of conversations it stands for.
    /// </summary>
    private static string? TierText(JsonElement limit) => limit.ValueKind switch
    {
        JsonValueKind.String => limit.GetString(),
        JsonValueKind.Number when limit.TryGetInt64(out var conversations) => TierName(conversations),
        _ => null,
    };

    /// <summary>The tier a daily conversation count stands for, or the count itself as text.</summary>
    private static string TierName(long conversations) => conversations switch
    {
        50 => "TIER_50",
        250 => "TIER_250",
        1000 => "TIER_1K",
        2000 => "TIER_2K",
        10000 => "TIER_10K",
        100000 => "TIER_100K",
        -1 => "TIER_UNLIMITED",
        _ => conversations.ToString(CultureInfo.InvariantCulture),
    };

    private static AccountAlert ToAccountAlert(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        // Nested under `alert_info` in the reference, flat on the value in earlier examples.
        var severity = value.AlertInfo?.AlertSeverity ?? value.AlertSeverity;
        var status = value.AlertInfo?.AlertStatus ?? value.AlertStatus;
        var kind = value.AlertInfo?.AlertType ?? value.AlertType;

        return new AccountAlert
        {
            BusinessAccountId = businessAccountId,
            Timestamp = entryTime,
            EntityType = value.EntityType?.ToUpperInvariant() switch
            {
                "BUSINESS" => AccountAlertEntity.Business,
                "PHONE_NUMBER" => AccountAlertEntity.PhoneNumber,
                "CURRENT_STATUS_ID" => AccountAlertEntity.BusinessProfile,
                _ => AccountAlertEntity.Unknown,
            },
            RawEntityType = value.EntityType,
            EntityId = value.EntityId,
            Severity = severity?.ToUpperInvariant() switch
            {
                "INFORMATIONAL" => AccountAlertSeverity.Informational,
                "WARNING" => AccountAlertSeverity.Warning,
                "CRITICAL" => AccountAlertSeverity.Critical,
                _ => AccountAlertSeverity.Unknown,
            },
            RawSeverity = severity,
            Status = status?.ToUpperInvariant() switch
            {
                "ACTIVE" => AccountAlertStatus.Active,
                "NONE" => AccountAlertStatus.None,
                _ => AccountAlertStatus.Unknown,
            },
            RawStatus = status,
            Kind = kind?.ToUpperInvariant() switch
            {
                "INCREASED_CAPABILITIES_ELIGIBILITY_DEFERRED" => AccountAlertKind.IncreasedCapabilitiesEligibilityDeferred,
                "INCREASED_CAPABILITIES_ELIGIBILITY_FAILED" => AccountAlertKind.IncreasedCapabilitiesEligibilityFailed,
                "INCREASED_CAPABILITIES_ELIGIBILITY_NEED_MORE_INFO" => AccountAlertKind.IncreasedCapabilitiesEligibilityNeedMoreInfo,
                "OBA_APPROVED" => AccountAlertKind.OfficialBusinessAccountApproved,
                "OBA_REJECTED" => AccountAlertKind.OfficialBusinessAccountRejected,
                "PROFILE_PICTURE_LOST" => AccountAlertKind.ProfilePictureLost,
                _ => AccountAlertKind.Unknown,
            },
            RawKind = kind,
            Description = value.AlertInfo?.AlertDescription ?? value.AlertDescription,
        };
    }

    private static BusinessCapabilityChanged ToCapabilityChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        // The tier when Meta sent it; the retired per-phone number otherwise, which stood for
        // the same limit under its old name.
        var tier = TierText(value.MaxDailyConversationsPerBusiness)
            ?? (value.MaxDailyConversationPerPhone is { } perPhone ? TierName(perPhone) : null);

        return new BusinessCapabilityChanged
        {
            BusinessAccountId = businessAccountId,
            Timestamp = entryTime,
            MessagingLimit = PhoneNumberMapping.ParseTier(tier),
            RawMessagingLimit = tier,
            MaxDailyConversationsPerPhone = value.MaxDailyConversationPerPhone,
            MaxPhoneNumbersPerBusiness = value.MaxPhoneNumbersPerBusiness,
            MaxPhoneNumbersPerAccount = value.MaxPhoneNumbersPerWaba,
        };
    }

    private static PhoneNumberSecurityChanged ToSecurityChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        DisplayPhoneNumber = value.DisplayPhoneNumber,
        Event = value.Event?.ToUpperInvariant() switch
        {
            "PIN_CHANGED" => PhoneNumberSecurityEvent.PinChanged,
            "PIN_RESET_REQUEST" => PhoneNumberSecurityEvent.PinResetRequest,
            "PIN_REQUEST_SUCCESS" => PhoneNumberSecurityEvent.PinResetSucceeded,
            _ => PhoneNumberSecurityEvent.Unknown,
        },
        RawEvent = value.Event,
        RequesterId = value.Requester,
    };

    private static TemplateCategoryChanged ToCategoryChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        TemplateId = value.MessageTemplateId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        TemplateName = value.MessageTemplateName ?? string.Empty,
        TemplateLanguage = value.MessageTemplateLanguage ?? string.Empty,
        Category = TemplateMapping.ParseCategory(value.NewCategory),
        RawCategory = value.NewCategory,
        PreviousCategory = value.PreviousCategory is null ? null : TemplateMapping.ParseCategory(value.PreviousCategory),
        RawPreviousCategory = value.PreviousCategory,
        CorrectCategory = value.CorrectCategory is null ? null : TemplateMapping.ParseCategory(value.CorrectCategory),
        RawCorrectCategory = value.CorrectCategory,
        ChangesAt = FromUnixSeconds(value.CategoryUpdateTimestamp),
    };

    private static TemplateComponentsChanged ToComponentsChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        TemplateId = value.MessageTemplateId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        TemplateName = value.MessageTemplateName ?? string.Empty,
        TemplateLanguage = value.MessageTemplateLanguage ?? string.Empty,
        Header = value.MessageTemplateTitle,
        Body = value.MessageTemplateElement,
        Footer = value.MessageTemplateFooter,
        Buttons = [.. (value.MessageTemplateButtons ?? []).Select(button => new TemplateComponentButton
        {
            Type = button.Type,
            Text = button.Text,
            Url = button.Url,
            PhoneNumber = button.PhoneNumber,
        })],
    };

    private static PhoneNumberNameChanged ToPhoneNumberNameChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        DisplayPhoneNumber = value.DisplayPhoneNumber,
        Decision = ParseDecision(value.Decision),
        RawDecision = value.Decision,
        RequestedName = value.RequestedVerifiedName,
        RejectionReason = ParseRejection(value.RejectionReason),
        RawRejectionReason = value.RejectionReason,
    };

    private static FlowStatusChanged ToFlowStatusChange(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        FlowId = value.FlowId ?? string.Empty,
        // Absent when the Flow has just been created, which is the one case where there is no
        // previous state to report.
        PreviousStatus = FlowMapping.ParseStatus(value.OldStatus),
        RawPreviousStatus = value.OldStatus,
        Status = FlowMapping.ParseStatus(value.NewStatus),
        RawStatus = value.NewStatus,
        Message = value.Message,
    };

    private static FlowAlert ToFlowAlert(
        WebhookValue value,
        string businessAccountId,
        DateTimeOffset entryTime) => new()
    {
        BusinessAccountId = businessAccountId,
        Timestamp = entryTime,
        FlowId = value.FlowId ?? string.Empty,
        Kind = ParseAlertKind(value.Event),
        RawKind = value.Event,
        State = value.AlertState?.ToUpperInvariant() switch
        {
            "ACTIVATED" => FlowAlertState.Activated,
            "DEACTIVATED" => FlowAlertState.Deactivated,
            _ => FlowAlertState.Unknown,
        },
        Threshold = value.Threshold,
        Message = value.Message,
        RequestCount = value.RequestsCount,
        ErrorRate = value.ErrorRate,
        MedianLatency = value.P50Latency,
        NinetiethPercentileLatency = value.P90Latency,
        Errors = [.. (value.Errors ?? []).Select(error => new FlowAlertError
        {
            ErrorType = error.ErrorType,
            Count = error.ErrorCount,
            Rate = error.ErrorRate,
        })],
    };

    private static FlowAlertKind ParseAlertKind(string? name) => name?.ToUpperInvariant() switch
    {
        "CLIENT_ERROR_RATE" => FlowAlertKind.ClientErrorRate,
        "ENDPOINT_ERROR_RATE" => FlowAlertKind.EndpointErrorRate,
        "ENDPOINT_LATENCY" => FlowAlertKind.EndpointLatency,
        "ENDPOINT_AVAILABILITY" => FlowAlertKind.EndpointAvailability,
        _ => FlowAlertKind.Unknown,
    };

    private static PhoneNumberQualityEvent ParsePhoneNumberEvent(string? name) => name?.ToUpperInvariant() switch
    {
        "ONBOARDING" => PhoneNumberQualityEvent.Onboarding,
        "FLAGGED" => PhoneNumberQualityEvent.Flagged,
        "UNFLAGGED" => PhoneNumberQualityEvent.Unflagged,
        "UPGRADE" => PhoneNumberQualityEvent.Upgrade,
        "DOWNGRADE" => PhoneNumberQualityEvent.Downgrade,
        "THROUGHPUT_UPGRADE" => PhoneNumberQualityEvent.ThroughputUpgrade,
        _ => PhoneNumberQualityEvent.Unknown,
    };

    private static DisplayNameDecision ParseDecision(string? decision) => decision?.ToUpperInvariant() switch
    {
        "APPROVED" => DisplayNameDecision.Approved,
        "DEFERRED" => DisplayNameDecision.Deferred,
        "PENDING" => DisplayNameDecision.Pending,
        "REJECTED" => DisplayNameDecision.Rejected,
        _ => DisplayNameDecision.Unknown,
    };

    private static DisplayNameRejectionReason ParseRejection(string? reason) => reason?.ToUpperInvariant() switch
    {
        // Absent, or the literal string "NONE", both meaning the name was accepted.
        null or "NONE" => DisplayNameRejectionReason.None,
        // Meta documents these two identically: the name named a person.
        "NAME_EMPLOYEE_ISSUE" or "NAME_INDIVIDUAL_ISSUE" => DisplayNameRejectionReason.PersonalName,
        "NAME_ENDCLIENT_NOTRELATED" => DisplayNameRejectionReason.UnrelatedBusiness,
        "NAME_FORMAT_UNACCEPTABLE" => DisplayNameRejectionReason.UnacceptableFormat,
        "NAME_NOT_CONSISTENT" => DisplayNameRejectionReason.InconsistentWithBranding,
        _ => DisplayNameRejectionReason.Unknown,
    };

    private static TemplateStatusChangeReason ParseReason(string? reason) => reason?.ToUpperInvariant() switch
    {
        "NONE" => TemplateStatusChangeReason.None,
        "ABUSIVE_CONTENT" => TemplateStatusChangeReason.AbusiveContent,
        "INVALID_FORMAT" => TemplateStatusChangeReason.InvalidFormat,
        "SCAM" or "LOW_QUALITY" => TemplateStatusChangeReason.ScamOrLowQuality,
        _ => TemplateStatusChangeReason.Unknown,
    };

    private static WhatsAppEvent? ToEvent(
        WebhookMessage message,
        JsonElement raw,
        WebhookValue value,
        string phoneNumberId,
        string? display,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        // A notice that a user id changed names the customer only inside `system`. The id they
        // had before is the one an application knows them by, as `from` is the old number when
        // a number changed. The new one stands in only when there is nothing else, and never as
        // the sender's own id: beside the old number it would pair two different identities.
        var fromUserId = message.FromUserId ?? message.System?.PreviousUserId;
        var fromParentUserId = message.FromParentUserId ?? message.System?.PreviousParentUserId;

        if (message.Id is null
            || (message.From ?? fromUserId ?? fromParentUserId ?? message.System?.UserId) is not { } from)
        {
            return null;
        }

        var profile = ProfileOf(value, message.From, fromUserId);

        var common = new MessageFields(
            phoneNumberId,
            businessAccountId,
            display,
            TryTimestamp(message.Timestamp) ?? entryTime,
            message.Id,
            from,
            message.From,
            fromUserId,
            fromParentUserId,
            message.GroupId,
            profile?.Name,
            profile?.Username,
            message.Context?.Id,
            message.Context?.Forwarded == true || message.Context?.FrequentlyForwarded == true,
            message.Context?.FrequentlyForwarded == true,
            ToReferral(message.Referral),
            ToReferredProduct(message.Context?.ReferredProduct),
            ToIdentity(message.Identity));

        return message.Type switch
        {
            "text" when message.Text?.Body is { } body => New<TextMessage>(common) with { Text = body },
            "image" => Media(common, message.Image, IncomingMediaKind.Image, message.Errors),
            "audio" => Media(common, message.Audio, IncomingMediaKind.Audio, message.Errors),
            "video" => Media(common, message.Video, IncomingMediaKind.Video, message.Errors),
            "document" => Media(common, message.Document, IncomingMediaKind.Document, message.Errors),
            "sticker" => Media(common, message.Sticker, IncomingMediaKind.Sticker, message.Errors),
            "location" when message.Location is { } location => New<LocationMessage>(common) with
            {
                Location = new Location
                {
                    Latitude = location.Latitude,
                    Longitude = location.Longitude,
                    Name = location.Name,
                    Address = location.Address,
                },
            },
            "contacts" when message.Contacts is { Count: > 0 } contacts => New<ContactsMessage>(common) with
            {
                Contacts = [.. contacts.Select(ToContact)],
            },
            "reaction" when message.Reaction?.MessageId is { } reactedTo => New<ReactionMessage>(common) with
            {
                MessageId = reactedTo,
                // Meta writes a removed reaction as an empty emoji; a null is read the same way.
                Emoji = message.Reaction.Emoji ?? string.Empty,
            },
            "interactive" => Interactive(common, message.Interactive, raw),
            // A template quick-reply arrives as its own message type carrying the payload the
            // template attached, not as an interactive reply carrying a button id.
            "button" when message.Button?.Payload is { } payload => New<TemplateButtonReply>(common) with
            {
                Payload = payload,
                Text = message.Button.Text,
            },
            "order" when message.Order is { } order => New<OrderMessage>(common) with
            {
                CatalogId = order.CatalogId,
                Text = order.Text,
                Products = [.. (order.ProductItems ?? []).Select(item => new OrderProduct
                {
                    ProductRetailerId = item.ProductRetailerId,
                    Quantity = item.Quantity,
                    ItemPrice = item.ItemPrice,
                    Currency = item.Currency,
                })],
            },
            "request_welcome" => New<WelcomeRequest>(common),
            "system" => New<SystemMessage>(common) with
            {
                Body = message.System?.Body,
                Kind = message.System?.Type,
                NewWhatsAppId = message.System?.WaId,
                NewUserId = message.System?.UserId,
                NewParentUserId = message.System?.ParentUserId,
                PreviousUserId = message.System?.PreviousUserId,
                PreviousParentUserId = message.System?.PreviousParentUserId,
            },
            // The documented type for something WhatsApp could not carry, with Meta's own
            // errors saying what. Everything else — a type Meta added last week, or a known
            // type without the field that makes it what it is — is a message delivered
            // whole that this library cannot read, and it keeps its body.
            "unsupported" => Unsupported(common, message.Type, message.Errors),
            _ => Unknown(common, message.Type, interactiveType: null, raw),
        };
    }

    private static WhatsAppEvent Media(
        MessageFields common,
        WebhookMedia? media,
        IncomingMediaKind kind,
        List<GraphError>? errors) =>
        media?.Id is not { } id
            // No id is exactly the case Meta attaches an explanation to — 131052, "Media
            // download error". Dropping it leaves a handler with an unsupported message and
            // not a word about why.
            ? Unsupported(common, kind.ToString().ToLowerInvariant(), errors)
            : New<MediaMessage>(common) with
            {
                Kind = kind,
                MediaId = id,
                MimeType = media.MimeType,
                Sha256 = media.Sha256,
                Caption = media.Caption,
                FileName = media.FileName,
                IsVoice = media.Voice,
                IsAnimated = media.Animated,
            };

    private static WhatsAppEvent Interactive(
        MessageFields common,
        WebhookInteractive? interactive,
        JsonElement raw)
    {
        // A submitted Flow arrives here rather than as a message type of its own, and carries
        // the whole form rather than one tapped control.
        if (interactive?.FlowReply is { } flow)
        {
            return New<FlowReply>(common) with
            {
                Name = flow.Name,
                Body = flow.Body,
                ResponseJson = flow.ResponseJson ?? string.Empty,
            };
        }

        var reply = interactive?.ButtonReply ?? interactive?.ListReply;

        if (reply?.Id is not { } id)
        {
            // A reply of a kind this library does not know — Meta adds them — or one of a
            // known kind without its id. Either way the subtype is worth naming, and the
            // body is worth keeping.
            return Unknown(common, "interactive", interactive?.Type, raw);
        }

        return New<InteractiveReply>(common) with
        {
            Kind = interactive!.ButtonReply is not null
                ? InteractiveReplyKind.Button
                : InteractiveReplyKind.List,
            ReplyId = id,
            Title = reply.Title,
            Description = reply.Description,
        };
    }

    private static WhatsAppEvent? ToEvent(
        WebhookStatus status,
        string phoneNumberId,
        string? display,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        if (status.Id is null
            || (status.RecipientId ?? status.RecipientUserId ?? status.RecipientParentUserId) is not { } recipient)
        {
            return null;
        }

        return new MessageStatusChanged
        {
            PhoneNumberId = phoneNumberId,
            BusinessAccountId = businessAccountId,
            DisplayPhoneNumber = display,
            Timestamp = TryTimestamp(status.Timestamp) ?? entryTime,
            MessageId = status.Id,
            RecipientId = recipient,
            RecipientUserId = status.RecipientUserId,
            RecipientParentUserId = status.RecipientParentUserId,
            Status = status.Status switch
            {
                "sent" => MessageDeliveryStatus.Sent,
                "delivered" => MessageDeliveryStatus.Delivered,
                "read" => MessageDeliveryStatus.Read,
                "failed" => MessageDeliveryStatus.Failed,
                "played" => MessageDeliveryStatus.Played,
                "deleted" => MessageDeliveryStatus.Deleted,
                _ => MessageDeliveryStatus.Unknown,
            },
            RawStatus = status.Status,
            ConversationId = status.Conversation?.Id,
            ConversationCategory = status.Pricing?.Category ?? status.Conversation?.Origin?.Type,
            Billable = status.Pricing?.Billable,
            PricingType = status.Pricing?.Type,
            PricingModel = status.Pricing?.PricingModel,
            // Null when absent or unreadable, never the year-one default: a caller comparing
            // it against now to decide whether a free-form reply is still allowed would take
            // that for a window that closed long ago.
            ConversationExpiresAt = TryTimestamp(status.Conversation?.ExpirationTimestamp),
            CallbackData = status.CallbackData,
            Errors = status.Errors is { Count: > 0 } errors
                ? [.. errors.Select(e => e.ToError())]
                : [],
        };
    }

    private static UnsupportedMessage Unsupported(
        MessageFields common,
        string? type,
        List<GraphError>? errors) =>
        New<UnsupportedMessage>(common) with
        {
            Type = type ?? "unknown",
            Errors = errors is { Count: > 0 } reported
                ? [.. reported.Select(e => e.ToError())]
                : [],
        };

    private static UnknownMessage Unknown(
        MessageFields common,
        string? type,
        string? interactiveType,
        JsonElement raw) =>
        New<UnknownMessage>(common) with
        {
            Type = type ?? string.Empty,
            InteractiveType = interactiveType,
            Json = raw.GetRawText(),
        };

    private static TMessage New<TMessage>(MessageFields common)
        where TMessage : IncomingMessage, new() =>
        new()
        {
            PhoneNumberId = common.PhoneNumberId,
            BusinessAccountId = common.BusinessAccountId,
            DisplayPhoneNumber = common.Display,
            Timestamp = common.Timestamp,
            Id = common.Id,
            From = common.From,
            FromPhoneNumber = common.FromPhoneNumber,
            FromUserId = common.FromUserId,
            FromParentUserId = common.FromParentUserId,
            GroupId = common.GroupId,
            ProfileName = common.ProfileName,
            Username = common.Username,
            ReplyToMessageId = common.ReplyTo,
            IsForwarded = common.Forwarded,
            IsFrequentlyForwarded = common.FrequentlyForwarded,
            Referral = common.Referral,
            ReferredProduct = common.ReferredProduct,
            Identity = common.Identity,
        };

    private static MessageReferral? ToReferral(WebhookReferral? referral) =>
        referral is null
            ? null
            : new MessageReferral
            {
                SourceUrl = referral.SourceUrl,
                SourceType = referral.SourceType,
                SourceId = referral.SourceId,
                Headline = referral.Headline,
                Body = referral.Body,
                MediaType = referral.MediaType,
                ImageUrl = referral.ImageUrl,
                VideoUrl = referral.VideoUrl,
                ThumbnailUrl = referral.ThumbnailUrl,
                ClickId = referral.ClickId,
            };

    private static ReferredProduct? ToReferredProduct(WebhookReferredProduct? product) =>
        product is null ? null : new ReferredProduct(product.CatalogId, product.ProductRetailerId);

    private static MessageIdentity? ToIdentity(WebhookIdentity? identity) =>
        identity is null
            ? null
            : new MessageIdentity
            {
                KeyHash = identity.Hash,
                // A boolean in the platform documentation and a string in Meta's own SDK
                // types, so both are read.
                Acknowledged = identity.Acknowledged.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String when bool.TryParse(identity.Acknowledged.GetString(), out var flag) => flag,
                    _ => null,
                },
                CreatedAt = UnixSeconds(identity.CreatedTimestamp),
            };

    /// <summary>Reads Unix seconds sent as a number or as a string, or nothing at all.</summary>
    private static DateTimeOffset? UnixSeconds(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var seconds) => FromUnixSeconds(seconds),
        JsonValueKind.String => TryTimestamp(value.GetString()),
        _ => null,
    };

    private static WebhookProfile? ProfileOf(WebhookValue value, string? phoneNumber, string? userId)
    {
        foreach (var contact in value.Contacts ?? [])
        {
            // Either may be missing on both sides, and two missing ones are not a match.
            if ((phoneNumber is not null && contact.WaId == phoneNumber)
                || (userId is not null && contact.UserId == userId))
            {
                return contact.Profile;
            }
        }

        return null;
    }

    /// <summary>
    /// A click on a marketing message, or nothing when the action is of another type — which
    /// is then reported with its body.
    /// </summary>
    private static MarketingLinkClicked? ToEvent(
        WebhookUserAction action,
        string phoneNumberId,
        string? display,
        string businessAccountId,
        DateTimeOffset entryTime)
    {
        if (action.ActionType != "marketing_messages_link_click")
        {
            return null;
        }

        var click = action.LinkClick;

        return new MarketingLinkClicked
        {
            PhoneNumberId = phoneNumberId,
            BusinessAccountId = businessAccountId,
            DisplayPhoneNumber = display,
            Timestamp = UnixSeconds(action.Timestamp) ?? entryTime,
            Component = click?.ClickComponent switch
            {
                "cta" => MarketingClickComponent.CallToAction,
                "body" => MarketingClickComponent.Body,
                _ => MarketingClickComponent.Unknown,
            },
            RawComponent = click?.ClickComponent,
            ClickId = click?.ClickId,
            ProductId = click?.ProductId,
            TrackingToken = click?.TrackingToken,
        };
    }

    private static DateTimeOffset? TryTimestamp(string? timestamp) =>
        long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? FromUnixSeconds(seconds)
            : null;

    /// <summary>
    /// A moment from Unix seconds, or nothing when they are out of range — milliseconds, say.
    /// </summary>
    /// <remarks>
    /// Nothing rather than an exception: one unreadable timestamp must not cost every other
    /// event in the delivery.
    /// </remarks>
    private static DateTimeOffset? FromUnixSeconds(long? seconds) =>
        seconds is { } value
        && value >= DateTimeOffset.MinValue.ToUnixTimeSeconds()
        && value <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(value)
            : null;

    private static Contact ToContact(ContactPayload payload) => new()
    {
        Name = new ContactName
        {
            FormattedName = payload.Name?.FormattedName ?? string.Empty,
            FirstName = payload.Name?.FirstName,
            LastName = payload.Name?.LastName,
            MiddleName = payload.Name?.MiddleName,
            Prefix = payload.Name?.Prefix,
            Suffix = payload.Name?.Suffix,
        },
        Phones = [.. (payload.Phones ?? []).Select(p => new ContactPhone
        {
            Phone = p.Phone ?? string.Empty,
            Type = p.Type,
            WhatsAppId = p.WaId,
        })],
        Emails = [.. (payload.Emails ?? []).Select(e => new ContactEmail
        {
            Email = e.Email ?? string.Empty,
            Type = e.Type,
        })],
        Urls = [.. (payload.Urls ?? []).Select(u => new ContactUrl
        {
            Url = u.Url ?? string.Empty,
            Type = u.Type,
        })],
        Addresses = [.. (payload.Addresses ?? []).Select(a => new ContactAddress
        {
            Street = a.Street,
            City = a.City,
            State = a.State,
            Zip = a.Zip,
            Country = a.Country,
            CountryCode = a.CountryCode,
            Type = a.Type,
        })],
        Organisation = payload.Org is { } org
            ? new ContactOrganisation
            {
                Company = org.Company,
                Department = org.Department,
                Title = org.Title,
            }
            : null,
        Birthday = DateOnly.TryParse(payload.Birthday, CultureInfo.InvariantCulture, out var birthday)
            ? birthday
            : null,
        // vCards allow partial dates a DateOnly cannot hold, so the raw string survives.
        RawBirthday = payload.Birthday,
    };

    private readonly record struct MessageFields(
        string PhoneNumberId,
        string BusinessAccountId,
        string? Display,
        DateTimeOffset Timestamp,
        string Id,
        string From,
        string? FromPhoneNumber,
        string? FromUserId,
        string? FromParentUserId,
        string? GroupId,
        string? ProfileName,
        string? Username,
        string? ReplyTo,
        bool Forwarded,
        bool FrequentlyForwarded,
        MessageReferral? Referral,
        ReferredProduct? ReferredProduct,
        MessageIdentity? Identity);
}
