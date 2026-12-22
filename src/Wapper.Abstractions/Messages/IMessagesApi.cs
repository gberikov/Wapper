using Wapper.Media;

namespace Wapper.Messages;

/// <summary>
/// Sending messages, and acknowledging the ones that arrive.
/// </summary>
/// <remarks>
/// <para>
/// Every send takes its recipient as a phone number or as a business-scoped user id, such as
/// <c>US.13491208655302741918</c>, which is all there is for a customer whose number WhatsApp
/// withheld. <c>IncomingMessage.From</c> is whichever of the two to answer at. One-tap, zero-tap
/// and copy-code authentication templates need the number, and fail with
/// <see cref="WhatsAppErrorCodes.BusinessScopedUserIdNotSupported"/> without it.
/// </para>
/// <para>
/// Every send takes an optional <c>replyToMessageId</c>. Passing the id of a message the
/// customer sent shows the reply quoted beneath it, which is worth doing whenever the
/// conversation has more than one thread running.
/// </para>
/// <para>
/// Every send also takes an optional <c>callbackData</c>: up to 512 characters of your own
/// that Meta hands back untouched on every delivery status the message produces. It is the
/// way to match a status against your own records without keeping a table of message ids.
/// </para>
/// <para>
/// Outside the 24-hour customer service window only a template message is allowed. Anything
/// else is rejected with <see cref="WhatsAppErrorCodes.ReEngagementRequired"/>, whatever it
/// contains.
/// </para>
/// </remarks>
public interface IMessagesApi
{
    /// <summary>Sends a text message.</summary>
    /// <param name="to">Recipient: a phone number in international format, or a business-scoped user id.</param>
    /// <param name="text">The message. Up to 4096 characters.</param>
    /// <param name="previewUrl">
    /// Whether WhatsApp should render a preview of the first link in the text. Off by
    /// default, because a preview is fetched from the link at send time and slows delivery.
    /// </param>
    /// <param name="replyToMessageId">A message to quote.</param>
    /// <param name="callbackData">Echoed back on this message's delivery statuses.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    Task<SentMessage> SendTextAsync(
        string to,
        string text,
        bool previewUrl = false,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends an image.</summary>
    Task<SentMessage> SendImageAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a video.</summary>
    Task<SentMessage> SendVideoAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends audio.</summary>
    /// <remarks>WhatsApp shows audio without a caption, so there is nowhere to put one.</remarks>
    Task<SentMessage> SendAudioAsync(
        string to,
        MediaSource media,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends audio, as a voice message or as a file.</summary>
    /// <param name="to">Recipient: a phone number in international format, or a business-scoped user id.</param>
    /// <param name="media">The file.</param>
    /// <param name="voice">
    /// Whether to send it as a voice message, which downloads by itself, shows the business's
    /// picture and can be transcribed. The file has to be mono Ogg with the Opus codec; above
    /// 512 KB WhatsApp shows a download icon instead of the play one.
    /// </param>
    /// <param name="replyToMessageId">A message to quote.</param>
    /// <param name="callbackData">Echoed back on this message's delivery statuses.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    Task<SentMessage> SendAudioAsync(
        string to,
        MediaSource media,
        bool voice,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a document.</summary>
    /// <param name="to">Recipient: a phone number in international format, or a business-scoped user id.</param>
    /// <param name="media">The file.</param>
    /// <param name="caption">Text shown with the document.</param>
    /// <param name="fileName">
    /// The name the recipient sees and saves it under. Worth setting: without it WhatsApp
    /// falls back to the name recorded at upload time, which is rarely meaningful.
    /// </param>
    /// <param name="replyToMessageId">A message to quote.</param>
    /// <param name="callbackData">Echoed back on this message's delivery statuses.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    Task<SentMessage> SendDocumentAsync(
        string to,
        MediaSource media,
        string? caption = null,
        string? fileName = null,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a sticker.</summary>
    /// <remarks>webp only: 100 KB static, 500 KB animated.</remarks>
    Task<SentMessage> SendStickerAsync(
        string to,
        MediaSource media,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a location.</summary>
    Task<SentMessage> SendLocationAsync(
        string to,
        Location location,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends one or more contact cards.</summary>
    Task<SentMessage> SendContactsAsync(
        string to,
        IEnumerable<Contact> contacts,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reacts to a message with an emoji.</summary>
    /// <param name="to">The other party in the conversation.</param>
    /// <param name="messageId">The message being reacted to.</param>
    /// <param name="emoji">A single emoji.</param>
    /// <param name="callbackData">Echoed back on this message's delivery statuses.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <remarks>
    /// A second reaction to the same message replaces the first; there is only ever one
    /// reaction per message per sender.
    /// </remarks>
    Task<SentMessage> SendReactionAsync(
        string to,
        string messageId,
        string emoji,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Takes back a reaction.</summary>
    Task<SentMessage> RemoveReactionAsync(
        string to,
        string messageId,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message with up to three reply buttons.</summary>
    Task<SentMessage> SendButtonsAsync(
        string to,
        ButtonMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message that opens a list of choices.</summary>
    Task<SentMessage> SendListAsync(
        string to,
        ListMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message with a single button that opens a link.</summary>
    Task<SentMessage> SendCallToActionAsync(
        string to,
        CallToActionMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the customer to share a location, with a button that opens the map.
    /// </summary>
    /// <param name="to">Recipient: a phone number in international format, or a business-scoped user id.</param>
    /// <param name="body">The text above the button. Up to 1024 characters.</param>
    /// <param name="replyToMessageId">A message to quote.</param>
    /// <param name="callbackData">Echoed back on this message's delivery statuses.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <remarks>
    /// What they pick arrives on the webhook as a <c>LocationMessage</c>, exactly as a
    /// location they shared unprompted would.
    /// </remarks>
    Task<SentMessage> SendLocationRequestAsync(
        string to,
        string body,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a message that opens a Flow: a form the customer fills in inside WhatsApp.
    /// </summary>
    /// <remarks>
    /// The Flow has to be published — see <c>IFlowsApi</c> — unless
    /// <see cref="FlowMessage.Draft"/> is set. What the customer submits arrives on the
    /// webhook as a <c>FlowReply</c> carrying the <see cref="FlowMessage.FlowToken"/> this
    /// send set, which is the only thing tying the two together.
    /// </remarks>
    Task<SentMessage> SendFlowAsync(
        string to,
        FlowMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message that shows one product from a catalog.</summary>
    /// <remarks>
    /// Error <c>131009</c> usually means the catalog does not have the product, or was
    /// connected to the account so recently that it has not synced yet.
    /// </remarks>
    Task<SentMessage> SendProductAsync(
        string to,
        ProductMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message that shows up to 30 products from a catalog.</summary>
    /// <remarks>
    /// Products the catalog does not have are left out and the message still goes. It fails,
    /// with <c>131009</c>, only when none is found.
    /// </remarks>
    Task<SentMessage> SendProductListAsync(
        string to,
        ProductListMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message with a button that opens the whole catalog.</summary>
    Task<SentMessage> SendCatalogAsync(
        string to,
        CatalogMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends 2 to 10 cards side by side, each with a picture or a video and buttons.
    /// </summary>
    Task<SentMessage> SendCarouselAsync(
        string to,
        CarouselMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends 2 to 10 products from one catalog side by side.</summary>
    Task<SentMessage> SendProductCarouselAsync(
        string to,
        ProductCarouselMessage message,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a message built from an approved template.</summary>
    /// <remarks>The only kind of message allowed outside the 24-hour customer service window.</remarks>
    Task<SentMessage> SendTemplateAsync(
        string to,
        TemplateMessage template,
        string? replyToMessageId = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends an approved marketing template through the Marketing Messages API
    /// (<c>/marketing_messages</c>).
    /// </summary>
    /// <param name="to">Recipient: a phone number in international format, or a business-scoped user id.</param>
    /// <param name="template">The template and its values, built as for <see cref="SendTemplateAsync"/>.</param>
    /// <param name="productPolicy">
    /// What happens when the account has not finished onboarding. Left unset, Meta falls back
    /// to the Cloud API silently; <see cref="MarketingProductPolicy.Strict"/> fails instead.
    /// </param>
    /// <param name="shareMessageActivity">
    /// Overrides, for this message, whether reads and clicks are shared with Meta to optimise
    /// delivery. Left unset, the account's own setting applies.
    /// </param>
    /// <param name="callbackData">
    /// Echoed back on this message's delivery statuses. Meta's request schema for this
    /// endpoint does not list it, though its guide says the payload is the Cloud API's; left
    /// unset, nothing is sent.
    /// </param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <remarks>
    /// <para>
    /// Meta stops taking marketing templates on <see cref="SendTemplateAsync"/> on 13 October
    /// 2027 — at once for accounts created from 13 April 2027. This is where they go instead.
    /// Only marketing templates are accepted: a utility or authentication one is refused with
    /// <see cref="WhatsAppErrorCodes.OnlyMarketingTemplatesSupported"/> or
    /// <see cref="WhatsAppErrorCodes.OnlyMarketingMessagesSupported"/>. Which endpoint a
    /// template belongs to follows its latest category, which Meta can change after approval;
    /// keeping track of it is the caller's job, and the sending guide shows how.
    /// </para>
    /// <para>
    /// Paced and retried exactly like every other send, against the same phone number's
    /// budgets.
    /// </para>
    /// <para>
    /// <see cref="WhatsAppCredentials.MessagingAccountId"/> is not sent here: Meta documents
    /// no way to choose the Messaging account on this endpoint.
    /// </para>
    /// </remarks>
    Task<SentMessage> SendMarketingTemplateAsync(
        string to,
        TemplateMessage template,
        MarketingProductPolicy? productPolicy = null,
        bool? shareMessageActivity = null,
        string? callbackData = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a received message as read, putting the blue ticks on the customer's screen.
    /// </summary>
    /// <param name="messageId">The message that was read.</param>
    /// <param name="showTyping">
    /// Whether to show a typing indicator as well. It runs for up to 25 seconds, or until
    /// the next message is sent, so only set it when a reply really is coming.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task MarkAsReadAsync(
        string messageId,
        bool showTyping = false,
        CancellationToken cancellationToken = default);
}
