using System.Text.RegularExpressions;
using Wapper.Internal;
using Wapper.Media;

namespace Wapper.Messages;

/// <summary>Sending messages for one tenant.</summary>
internal sealed partial class MessagesApi(GraphApiClient client, string tenant) : IMessagesApi
{
    /// <summary>Meta's ceiling on the opaque data it hands back on a status.</summary>
    private const int MaxCallbackDataLength = 512;

    /// <summary>Meta's ceiling on the body of a text message.</summary>
    private const int MaxTextLength = 4096;

    public Task<SentMessage> SendTextAsync(
        string to,
        string text,
        bool previewUrl = false,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        MessageMapping.Limit(text, MaxTextLength, "The body of a text message", nameof(text));

        return SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "text";
                payload.Text = new TextPayload
                {
                    Body = text,
                    // Only written when asked for: a preview is fetched from the link while
                    // the message is being sent, which delays delivery.
                    PreviewUrl = previewUrl ? true : null,
                };
            },
            cancellationToken);
    }

    public Task<SentMessage> SendImageAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "image";
                payload.Image = media.ToPayload(caption);
            },
            cancellationToken);

    public Task<SentMessage> SendVideoAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "video";
                payload.Video = media.ToPayload(caption);
            },
            cancellationToken);

    public Task<SentMessage> SendAudioAsync(
        string to,
        MediaSource media,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAudioAsync(to, media, voice: false, replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendAudioAsync(
        string to,
        MediaSource media,
        bool voice,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "audio";
                payload.Audio = media.ToPayload();
                payload.Audio.Voice = voice ? true : null;
            },
            cancellationToken);

    public Task<SentMessage> SendDocumentAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? fileName = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "document";
                payload.Document = media.ToPayload(caption, fileName);
            },
            cancellationToken);

    public Task<SentMessage> SendStickerAsync(
        string to,
        MediaSource media,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "sticker";
                payload.Sticker = media.ToPayload();
            },
            cancellationToken);

    public Task<SentMessage> SendLocationAsync(
        string to,
        Location location,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "location";
                payload.Location = location.ToPayload();
            },
            cancellationToken);

    public Task<SentMessage> SendContactsAsync(
        string to,
        IEnumerable<Contact> contacts,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contacts);

        var cards = contacts.Select(c => c.ToPayload()).ToList();
        if (cards.Count == 0)
        {
            throw new ArgumentException("A contacts message needs at least one card.", nameof(contacts));
        }

        return SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "contacts";
                payload.Contacts = cards;
            },
            cancellationToken);
    }

    public Task<SentMessage> SendReactionAsync(
        string to,
        string messageId,
        string emoji,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);

        return ReactAsync(to, messageId, emoji, callbackData, cancellationToken);
    }

    public Task<SentMessage> RemoveReactionAsync(
        string to,
        string messageId,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        // An empty emoji is how a reaction is taken back. There is no separate endpoint.
        return ReactAsync(to, messageId, string.Empty, callbackData, cancellationToken);
    }

    public Task<SentMessage> SendButtonsAsync(
        string to,
        ButtonMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendListAsync(
        string to,
        ListMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendCallToActionAsync(
        string to,
        CallToActionMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendLocationRequestAsync(
        string to,
        string body,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        // An interactive body like the others, with their 1024-character limit and Meta's
        // bare 100 when it is passed.
        MessageMapping.Limit(
            body,
            MessageMapping.MaxInteractiveBodyLength,
            "The body of a location request",
            nameof(body));

        return SendInteractiveAsync(
            to,
            new InteractivePayload
            {
                Type = "location_request_message",
                Body = new InteractiveTextPayload { Text = body },
                // The one action this type takes, and Meta insists on it by name.
                Action = new InteractiveActionPayload { Name = "send_location" },
            },
            replyToMessageId,
            callbackData,
            cancellationToken);
    }

    public Task<SentMessage> SendFlowAsync(
        string to,
        FlowMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendProductAsync(
        string to,
        ProductMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendProductListAsync(
        string to,
        ProductListMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendCatalogAsync(
        string to,
        CatalogMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendCarouselAsync(
        string to,
        CarouselMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendProductCarouselAsync(
        string to,
        ProductCarouselMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default) =>
        SendInteractiveAsync(to, message.ToPayload(), replyToMessageId, callbackData, cancellationToken);

    public Task<SentMessage> SendTemplateAsync(
        string to,
        TemplateMessage template,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        var payloadTemplate = template.ToPayload();

        return SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "template";
                payload.Template = payloadTemplate;
            },
            cancellationToken);
    }

    public Task<SentMessage> SendMarketingTemplateAsync(
        string to,
        TemplateMessage template,
        MarketingProductPolicy? productPolicy = null,
        bool? shareMessageActivity = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default)
    {
        var payloadTemplate = template.ToPayload();

        return SendAsync(
            to,
            replyToMessageId: null,
            callbackData,
            payload =>
            {
                payload.Type = "template";
                payload.Template = payloadTemplate;
                payload.ProductPolicy = productPolicy switch
                {
                    null => null,
                    MarketingProductPolicy.CloudApiFallback => "CLOUD_API_FALLBACK",
                    MarketingProductPolicy.Strict => "STRICT",
                    _ => throw new ArgumentOutOfRangeException(nameof(productPolicy)),
                };
                payload.MessageActivitySharing = shareMessageActivity;
            },
            cancellationToken,
            endpoint: "marketing_messages",
            operation: "marketing_messages.send_template");
    }

    public async Task MarkAsReadAsync(
        string messageId,
        bool showTyping = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        var credentials = await client.ResolveCredentialsAsync(tenant, cancellationToken)
            .ConfigureAwait(false);

        var payload = new SendMessagePayload
        {
            // A read receipt goes to the same endpoint as a message, distinguished by
            // carrying a status instead of a recipient and a type.
            RecipientType = null,
            Status = "read",
            MessageId = messageId,
            TypingIndicator = showTyping ? new TypingIndicatorPayload() : null,
        };

        var response = await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    Path = $"{credentials.PhoneNumberId}/messages",
                    Kind = GraphCallKind.Message,
                    Operation = "messages.mark_read",
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.SendMessagePayload),
                },
                WhatsAppJsonContext.Default.SendMessageResponse,
                cancellationToken)
            .ConfigureAwait(false);

        // The one answer this call gives. An explicit false on a 200 would otherwise read
        // as the receipt having been delivered.
        if (response.Success is false)
        {
            throw new WhatsAppException(
                "The Cloud API answered the read receipt with \"success\": false and no " +
                "error object, so the message was not marked read.");
        }
    }

    /// <remarks>
    /// The interactive kinds differ only in the payload they build, so they share the send
    /// rather than repeating it.
    /// </remarks>
    private Task<SentMessage> SendInteractiveAsync(
        string to,
        InteractivePayload interactive,
        string? replyToMessageId,
        string? callbackData,
        CancellationToken cancellationToken) =>
        SendAsync(
            to,
            replyToMessageId,
            callbackData,
            payload =>
            {
                payload.Type = "interactive";
                payload.Interactive = interactive;
            },
            cancellationToken);

    private Task<SentMessage> ReactAsync(
        string to,
        string messageId,
        string emoji,
        string? callbackData,
        CancellationToken cancellationToken) =>
        SendAsync(
            to,
            replyToMessageId: null,
            callbackData,
            payload =>
            {
                payload.Type = "reaction";
                payload.Reaction = new ReactionPayload { MessageId = messageId, Emoji = emoji };
            },
            cancellationToken);

    private async Task<SentMessage> SendAsync(
        string to,
        string? replyToMessageId,
        string? callbackData,
        Action<SendMessagePayload> build,
        CancellationToken cancellationToken,
        string endpoint = "messages",
        string? operation = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(to);

        if (callbackData is { Length: > MaxCallbackDataLength })
        {
            // Meta answers an oversized one with a bare 100 that says nothing about which
            // field it objected to.
            throw new ArgumentException(
                $"Callback data is at most {MaxCallbackDataLength} characters, and this one is " +
                $"{callbackData.Length}. Keep the rest against the message id instead.",
                nameof(callbackData));
        }

        var isUserId = UserId().IsMatch(to);
        var recipient = isUserId ? to : NormalizeRecipient(to);

        var credentials = await client.ResolveCredentialsAsync(tenant, cancellationToken)
            .ConfigureAwait(false);

        var payload = new SendMessagePayload
        {
            // Documented for /messages only. The /marketing_messages schema does not list it
            // and allows nothing it does not list.
            MessagingAccountId = endpoint == "messages" && !string.IsNullOrWhiteSpace(credentials.MessagingAccountId)
                ? credentials.MessagingAccountId
                : null,
            To = isUserId ? null : recipient,
            Recipient = isUserId ? recipient : null,
            CallbackData = callbackData,
            Context = replyToMessageId is null
                ? null
                : new MessageContextPayload { MessageId = replyToMessageId },
        };
        build(payload);

        var response = await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    // The Marketing Messages API shares the phone number, the payload and the
                    // pacing budgets; only the endpoint differs.
                    Path = $"{credentials.PhoneNumberId}/{endpoint}",
                    Kind = GraphCallKind.Message,
                    // The message type is in the span name rather than a tag: there are a
                    // dozen of them, so it stays aggregatable, and "template sends are slow"
                    // is exactly the question a trace is opened to answer.
                    Operation = operation ?? $"messages.send_{payload.Type}",
                    // Named so the pair allowance is counted per conversation. Without it the
                    // client would pace the phone number and walk straight into 131056. The
                    // normalised form, so "+7 700 000 00 01" and "77000000001" share one
                    // allowance instead of getting one each.
                    Recipient = recipient,
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.SendMessagePayload),
                },
                WhatsAppJsonContext.Default.SendMessageResponse,
                cancellationToken)
            .ConfigureAwait(false);

        var message = response.Messages?.FirstOrDefault();

        if (message?.Id is null)
        {
            throw new WhatsAppException(
                "The Cloud API accepted the message but returned no message id, so there is " +
                "nothing to match its delivery status against.");
        }

        var contact = response.Contacts?.FirstOrDefault();

        return new SentMessage
        {
            Id = message.Id,
            // The recipient as WhatsApp knows them, which is not always the number dialled.
            RecipientId = contact?.WaId ?? contact?.UserId ?? contact?.Input,
            Status = message.MessageStatus,
        };
    }

    /// <summary>
    /// A business-scoped user id: a country, <c>ENT</c> for a parent one, and up to 128 letters
    /// and digits. A phone number has no letters, so the two cannot be confused.
    /// </summary>
    [GeneratedRegex(@"^[A-Z]{2}\.(ENT\.)?[A-Za-z0-9]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UserId();

    /// <summary>
    /// A phone number as the Cloud API wants it: digits, country code first, nothing else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Numbers are stored in E.164, with the leading <c>+</c>, and Meta hands them back on the
    /// webhook without it. Rather than leave every caller to guess which form the API takes —
    /// and nobody wants to find out with a wave of two thousand messages — the punctuation of
    /// a written-down number is stripped here: <c>+</c>, spaces, hyphens, brackets and dots.
    /// </para>
    /// <para>
    /// Anything else is refused rather than sent, because it is not a phone number and Meta
    /// would answer it with a bare <c>100</c> saying nothing about which field it meant.
    /// </para>
    /// </remarks>
    private static string NormalizeRecipient(string to)
    {
        var digits = new char[to.Length];
        var length = 0;

        foreach (var character in to)
        {
            if (char.IsAsciiDigit(character))
            {
                digits[length++] = character;
            }
            else if (!IsPhonePunctuation(character))
            {
                throw new ArgumentException(
                    $"'{to}' is neither a phone number nor a business-scoped user id. The Cloud " +
                    "API takes a number in international format — country code first, no leading " +
                    "zero — and this client strips the '+', spaces, hyphens, brackets and dots " +
                    "from it. A user id is passed exactly as the webhook gave it, such as " +
                    "'US.13491208655302741918'.",
                    nameof(to));
            }
        }

        return length > 0
            ? new string(digits, 0, length)
            : throw new ArgumentException(
                $"'{to}' has no digits in it, so there is nobody to send to.",
                nameof(to));
    }

    /// <summary>
    /// The recipient of a raw call as the pair allowance is keyed, so a number written with a
    /// plus shares it with the typed sends.
    /// </summary>
    /// <remarks>
    /// Anything that is not a phone number is left alone: a user id is keyed as it is, and a
    /// raw call may address a recipient this library has no typed form for.
    /// </remarks>
    internal static string PairKey(string recipient) =>
        recipient.All(static c => char.IsAsciiDigit(c) || IsPhonePunctuation(c))
            ? new string([.. recipient.Where(char.IsAsciiDigit)])
            : recipient;

    private static bool IsPhonePunctuation(char character) =>
        character is '+' or ' ' or '-' or '(' or ')' or '.';
}
