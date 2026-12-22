using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Wapper;
using Wapper.AotSmoke;
using Wapper.AspNetCore;
using Wapper.Webhooks;

// The smallest application that exercises everything the packages claim to do under Native
// AOT: the container, source-generated serialization, the webhook endpoint with its
// signature check, parsing and dispatch, and the client sending through the paced transport.
// The Cloud API is stood in for by a handler that answers in-process; nothing here reaches
// the network beyond the loopback interface.
//
// Exit code 0 means every check passed. Anything else names the check that did not.

const string AppSecret = "smoke-app-secret";

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();

var cloudApi = new FakeCloudApi();
var seen = new Seen();

// Read from the "WhatsApp" section rather than set in code, so the source-generated binder runs
// trimmed — a reflection-based one would bind nothing here and fail the handshake below.
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["WhatsApp:AccessToken"] = "smoke-token",
    ["WhatsApp:PhoneNumberId"] = "106540352242922",
    ["WhatsApp:WhatsAppBusinessAccountId"] = "102290129340398",
    ["WhatsApp:AppSecret"] = AppSecret,
    ["WhatsApp:WebhookVerifyToken"] = "smoke-verify",
});

builder.Services.AddSingleton(seen);
builder.Services
    .AddWhatsApp()
    .ConfigurePrimaryHttpMessageHandler(() => cloudApi);

builder.Services.AddWhatsAppWebhookHandler<Recorder<TextMessage>, TextMessage>(ServiceLifetime.Singleton);
builder.Services.AddWhatsAppWebhookHandler<Recorder<UnknownMessage>, UnknownMessage>(ServiceLifetime.Singleton);
builder.Services.AddWhatsAppWebhookHandler<Recorder<UnknownEvent>, UnknownEvent>(ServiceLifetime.Singleton);
builder.Services.AddWhatsAppWebhookHandler<Recorder<TemplateCategoryChanged>, TemplateCategoryChanged>(ServiceLifetime.Singleton);
builder.Services.AddWhatsAppWebhookHandler<Recorder<AccountUpdated>, AccountUpdated>(ServiceLifetime.Singleton);
builder.Services.AddWhatsAppWebhookHandler<Recorder<MarketingLinkClicked>, MarketingLinkClicked>(ServiceLifetime.Singleton);
// Scoped, the default: resolved from the scope each event is dispatched in.
builder.Services.AddWhatsAppWebhookHandler<Recorder<WhatsAppEvent>, WhatsAppEvent>();

var app = builder.Build();
app.MapWhatsAppWebhook("/whatsapp");

await app.StartAsync();

try
{
    var address = app.Services.GetRequiredService<IServer>().Features
        .Get<IServerAddressesFeature>()!.Addresses.First();
    using var http = new HttpClient { BaseAddress = new Uri(address) };

    // 1. The subscription handshake.
    var challenge = await http.GetStringAsync(
        "/whatsapp?hub.mode=subscribe&hub.verify_token=smoke-verify&hub.challenge=4242");
    Check(challenge == "4242", "handshake echoes the challenge");

    // 2. A signed delivery carrying a text, a message of a type nobody has seen, and one
    //    the parser cannot read, followed by a typed account-level field.
    const string Delivery = """
        {"object":"whatsapp_business_account","entry":[{"id":"102290129340398","time":1746169200,"changes":[
          {"field":"messages","value":{"messaging_product":"whatsapp",
            "metadata":{"display_phone_number":"15550001111","phone_number_id":"106540352242922"},
            "messages":[
              {"from":"79000000001","id":"wamid.TEXT","timestamp":"1755000000","type":"text","text":{"body":"hello"}},
              {"from":"79000000001","id":"wamid.NEW","timestamp":"1755000000","type":"hologram","hologram":{"x":1}},
              {"from":"79000000001","id":"wamid.BAD","timestamp":"1755000000","type":"text","text":{"body":42}}]}},
          {"field":"template_category_update","value":{"message_template_id":278077987957091,
            "message_template_name":"welcome","message_template_language":"en_US",
            "previous_category":"UTILITY","new_category":"MARKETING"}}]}]}
        """;

    var accepted = await PostAsync(http, Delivery, Sign(Delivery, AppSecret));
    Check(accepted == HttpStatusCode.OK, $"signed delivery is accepted ({accepted})");
    Check(seen.Of<TextMessage>().SingleOrDefault()?.Text == "hello", "text message reached its handler");
    Check(seen.Of<UnknownMessage>().SingleOrDefault()?.Type == "hologram", "unknown message type reached its handler");
    Check(seen.Of<UnknownEvent>().SingleOrDefault()?.Json.Contains("wamid.BAD", StringComparison.Ordinal) == true,
        "unreadable item reported on its own");
    Check(seen.Of<TemplateCategoryChanged>().SingleOrDefault()?.PreviousCategory == Wapper.Templates.TemplateCategory.Utility,
        "template category change is typed");
    Check(seen.Everything.Count == 4, $"catch-all handler saw every event ({seen.Everything.Count})");

    var forged = await PostAsync(http, Delivery, Sign(Delivery, "somebody-else"));
    Check(forged == HttpStatusCode.Forbidden, $"forged signature is refused ({forged})");

    // The Marketing Messages API terms: the entry is a business portfolio, and the account
    // the delivery is routed and reported by is the one in waba_info.
    const string Terms = """
        {"object":"whatsapp_business_account","entry":[{"id":"2949482758682047","time":1744823932,"changes":[
          {"field":"account_update","value":{"event":"MM_LITE_TERMS_SIGNED",
            "waba_info":{"owner_business_id":"2329417887457253","waba_id":"102290129340398"}}}]}]}
        """;

    var terms = await PostAsync(http, Terms, Sign(Terms, AppSecret));
    Check(terms == HttpStatusCode.OK, $"terms delivery is routed by waba_info ({terms})");
    Check(seen.Of<AccountUpdated>().SingleOrDefault() is
        { Event: AccountUpdateEvent.MarketingMessagesTermsSigned, BusinessAccountId: "102290129340398" },
        "accepted terms are typed");

    // A click on a marketing message: user_actions on the messages field.
    const string Click = """
        {"object":"whatsapp_business_account","entry":[{"id":"102290129340398","changes":[{"field":"messages",
          "value":{"messaging_product":"whatsapp","metadata":{"phone_number_id":"106540352242922"},
            "user_actions":[{"action_type":"marketing_messages_link_click","timestamp":"1764612345",
              "marketing_messages_link_click_data":{"click_component":"cta","click_id":"click_9"}}]}}]}]}
        """;

    var clicked = await PostAsync(http, Click, Sign(Click, AppSecret));
    Check(clicked == HttpStatusCode.OK, $"click delivery accepted ({clicked})");
    Check(seen.Of<MarketingLinkClicked>().SingleOrDefault() is
        { Component: MarketingClickComponent.CallToAction, ClickId: "click_9" },
        "marketing link click is typed");

    // 3. Sending through the client: credentials from options, the limiter, the transport
    //    and the source-generated response.
    var client = app.Services.GetRequiredService<IWhatsAppClient>();
    var sent = await client.Messages.SendTextAsync("79000000001", "hi there");
    Check(sent.Id == "wamid.SMOKE", $"send returns the id the API gave ({sent.Id})");
    Check(cloudApi.LastBody?.Contains("\"hi there\"", StringComparison.Ordinal) == true, "send serialized the body");
    Check(cloudApi.LastRequest?.Headers.Authorization?.Parameter == "smoke-token", "send presented the token");

    await client.Messages.SendMarketingTemplateAsync(
        "79000000001",
        new Wapper.Messages.TemplateMessage { Name = "promo", Language = "ru" },
        Wapper.Messages.MarketingProductPolicy.Strict);
    Check(cloudApi.LastRequest?.RequestUri?.AbsolutePath.EndsWith("/marketing_messages", StringComparison.Ordinal) == true,
        "marketing template goes to the Marketing Messages API");
    Check(cloudApi.LastBody?.Contains("\"product_policy\":\"STRICT\"", StringComparison.Ordinal) == true,
        "marketing send serialized its policy");

    // 4. The typed error path and its classification.
    cloudApi.NextStatus = HttpStatusCode.BadRequest;
    cloudApi.NextBody = """{"error":{"code":131026,"message":"Message undeliverable","type":"OAuthException"}}""";
    try
    {
        await client.Messages.SendTextAsync("79000000002", "unreachable");
        Check(false, "an API error throws");
    }
    catch (WhatsAppApiException exception)
    {
        Check(exception.Code == 131026, "the error code is parsed");
        Check(exception.Error.Classify().Kind == WhatsAppFailureKind.RecipientUnreachable, "the error is classified");
    }

    // 5. Account settings: creative optimizations read from the JSON Meta sends.
    cloudApi.NextStatus = HttpStatusCode.OK;
    cloudApi.NextBody = """
        {"marketing_messages_onboarding_status":"ONBOARDED","disable_marketing_messages_on_cloud_api":false,
         "degrees_of_freedom_spec":{"data":[{"creative_features_spec":[{"image_touchups":"OPT_OUT"}]}]},"id":"1"}
        """;
    var settings = await client.Account.GetMarketingMessagesSettingsAsync();
    Check(settings.OnboardingStatus == Wapper.Accounts.MarketingMessagesOnboardingStatus.Onboarded,
        "onboarding status is read");
    Check(settings.CreativeFeatures.Features.GetValueOrDefault(Wapper.Templates.CreativeFeature.ImageTouchups)
        == Wapper.Templates.CreativeFeatureEnrollment.OptOut, "creative optimizations are read");
    await client.Account.SetCreativeFeaturesAsync(Wapper.Templates.CreativeFeatureSet.OptOutAll());
    Check(cloudApi.LastBody?.Contains("\"enroll_status\":\"OPT_OUT\"", StringComparison.Ordinal) == true,
        "creative optimizations are written");

    // 6. A carousel, whose cards nest an action inside an action, and the commerce settings.
    cloudApi.NextBody = """{"data":[{"is_cart_enabled":false,"is_catalog_visible":true,"id":"1"}]}""";
    var commerce = await client.PhoneNumbers.GetCommerceSettingsAsync();
    Check(commerce is { CartEnabled: false, CatalogVisible: true }, "commerce settings are read");

    cloudApi.NextBody = """{"messaging_product":"whatsapp","messages":[{"id":"wamid.CARDS"}]}""";
    var card = new Wapper.Messages.CarouselCard
    {
        Header = Wapper.Messages.InteractiveHeader.FromImage(Wapper.Media.MediaSource.FromId("42")),
        Buttons = [new Wapper.Messages.ReplyButton { Id = "more", Title = "Learn more" }],
    };
    await client.Messages.SendCarouselAsync(
        "79000000001",
        new Wapper.Messages.CarouselMessage { Body = "New", Cards = [card, card] });
    Check(cloudApi.LastBody?.Contains(
            """{"card_index":1,"type":"cta_url","header":{"type":"image","image":{"id":"42"}},"action":{"buttons":[{"type":"quick_reply","quick_reply":{"id":"more","title":"Learn more"}}]}}""",
            StringComparison.Ordinal) == true,
        "a carousel's cards are serialized");

    // 7. A carousel template, created, read back and sent: cards are the one part of a template
    // that goes through a JSON element of its own.
    cloudApi.NextBody = """{"id":"1","status":"PENDING","category":"MARKETING"}""";
    var templateCard = new Wapper.Templates.TemplateCard
    {
        Header = Wapper.Templates.TemplateHeader.FromProduct(),
        Buttons = [Wapper.Templates.TemplateButton.Product()],
    };
    await client.Templates.CreateAsync(new Wapper.Templates.Template
    {
        Name = "cards",
        Language = "en_US",
        Category = Wapper.Templates.TemplateCategory.Marketing,
        Body = new Wapper.Templates.TemplateBody { Text = "New" },
        Cards = [templateCard, templateCard],
    });
    const string DeclaredCard =
        """{"components":[{"type":"HEADER","format":"PRODUCT"},{"type":"BUTTONS","buttons":[{"type":"SPM","text":"View"}]}]}""";
    Check(cloudApi.LastBody?.Contains($"\"cards\":[{DeclaredCard},{DeclaredCard}]", StringComparison.Ordinal) == true,
        "a carousel template is created");

    cloudApi.NextBody = $$$"""{"data":[{"name":"cards","language":"en_US","category":"MARKETING","components":[{"type":"BODY","text":"New","example":{"body_text":"x"}},{"type":"CAROUSEL","cards":[{{{DeclaredCard}}}]}]}]}""";
    Wapper.Templates.Template? read = null;
    await foreach (var template in client.Templates.ListAsync())
    {
        read = template;
    }

    Check(read is not null && read.Cards is [{ Header.Format: Wapper.Templates.TemplateHeaderFormat.Product, Buttons.Count: 1 }]
        && read.Body.Examples.Count == 1, "a carousel template is read");

    cloudApi.NextBody = """{"messaging_product":"whatsapp","messages":[{"id":"wamid.CARDS"}]}""";
    await client.Messages.SendTemplateAsync("79000000001", new Wapper.Messages.TemplateMessage
    {
        Name = "cards",
        Language = "en_US",
        Components =
        [
            Wapper.Messages.TemplateComponent.Carousel(new Wapper.Messages.TemplateCardValues(
                Wapper.Messages.TemplateComponent.Header(Wapper.Messages.TemplateParameter.FromProduct("9", "sku")))),
        ],
    });
    Check(cloudApi.LastBody?.Contains(
            """{"card_index":0,"components":[{"type":"header","parameters":[{"type":"product","product":{"product_retailer_id":"sku","catalog_id":"9"}}]}]}""",
            StringComparison.Ordinal) == true,
        "a carousel template is sent");

    Console.WriteLine("Wapper AOT smoke: all checks passed.");
    return 0;
}
catch (SmokeFailure failure)
{
    Console.Error.WriteLine($"Wapper AOT smoke: FAILED — {failure.Message}");
    return 1;
}
finally
{
    await app.StopAsync();
}

static void Check(bool condition, string what)
{
    if (!condition)
    {
        throw new SmokeFailure(what);
    }

    Console.WriteLine($"  ok  {what}");
}

static async Task<HttpStatusCode> PostAsync(HttpClient http, string body, string signature)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "/whatsapp")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    request.Headers.TryAddWithoutValidation(WhatsAppWebhookSignature.HeaderName, signature);

    using var response = await http.SendAsync(request);
    return response.StatusCode;
}

static string Sign(string body, string secret) =>
    "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(secret),
        Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

namespace Wapper.AotSmoke
{
    internal sealed class SmokeFailure(string what) : Exception(what);

    /// <summary>Stands in for graph.facebook.com.</summary>
    internal sealed class FakeCloudApi : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        public HttpStatusCode NextStatus { get; set; } = HttpStatusCode.OK;

        public string NextBody { get; set; } =
            """{"messaging_product":"whatsapp","contacts":[{"input":"79000000001","wa_id":"79000000001"}],"messages":[{"id":"wamid.SMOKE"}]}""";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(NextStatus)
            {
                Content = new StringContent(NextBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    internal sealed class Seen
    {
        public List<WhatsAppEvent> Everything { get; } = [];

        public List<WhatsAppEvent> Specific { get; } = [];

        public IEnumerable<TEvent> Of<TEvent>()
            where TEvent : WhatsAppEvent =>
            Specific.OfType<TEvent>();
    }

    internal sealed class Recorder<TEvent>(Seen seen) : IWhatsAppEventHandler<TEvent>
        where TEvent : WhatsAppEvent
    {
        public Task HandleAsync(TEvent notification, CancellationToken cancellationToken = default)
        {
            if (typeof(TEvent) == typeof(WhatsAppEvent))
            {
                seen.Everything.Add(notification);
            }
            else
            {
                seen.Specific.Add(notification);
            }

            return Task.CompletedTask;
        }
    }
}
