using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.Messages;
using Wapper.RateLimiting;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.Messages;

/// <summary>
/// The Marketing Messages API: the template body of <c>/messages</c> on another endpoint, with
/// two optional fields of its own.
/// </summary>
public class MarketingMessagesTests
{
    private const string Accepted = """
        {
          "messaging_product": "whatsapp",
          "contacts": [{"input": "79000000001", "wa_id": "79000000001"}],
          "messages": [{"id": "wamid.MM", "message_status": "held_for_quality_assessment"}]
        }
        """;

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
    };

    private static readonly TemplateMessage Promo = new()
    {
        Name = "seasonal_sale",
        Language = "ru",
        Components = [TemplateComponent.Body(TemplateParameter.FromText("Ada"))],
    };

    [Fact]
    public async Task It_goes_to_marketing_messages_and_returns_what_Meta_said()
    {
        var (messages, handler, _) = Create();

        var sent = await messages.SendMarketingTemplateAsync(
            "+7 900 000-00-01",
            Promo,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922/marketing_messages",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
        Assert.Equal("wamid.MM", sent.Id);
        Assert.Equal("79000000001", sent.RecipientId);
        // A status the Cloud API never sends on /messages, passed through as Meta wrote it.
        Assert.Equal("held_for_quality_assessment", sent.Status);
    }

    [Fact]
    public async Task Without_options_the_body_is_the_template_body_of_messages()
    {
        var (marketing, marketingHandler, _) = Create();
        var (cloud, cloudHandler, _) = Create();
        var ct = TestContext.Current.CancellationToken;

        await marketing.SendMarketingTemplateAsync("79000000001", Promo, cancellationToken: ct);
        await cloud.SendTemplateAsync("79000000001", Promo, cancellationToken: ct);

        var body = Body(marketingHandler);
        Assert.Equal(Body(cloudHandler).GetRawText(), body.GetRawText());
        Assert.False(body.TryGetProperty("product_policy", out _));
        Assert.False(body.TryGetProperty("message_activity_sharing", out _));
    }

    [Theory]
    [InlineData(MarketingProductPolicy.Strict, "STRICT")]
    [InlineData(MarketingProductPolicy.CloudApiFallback, "CLOUD_API_FALLBACK")]
    public async Task The_product_policy_is_written_when_given(MarketingProductPolicy policy, string wire)
    {
        var (messages, handler, _) = Create();

        await messages.SendMarketingTemplateAsync(
            "79000000001",
            Promo,
            productPolicy: policy,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(wire, Body(handler).GetProperty("product_policy").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Activity_sharing_is_written_when_given(bool share)
    {
        var (messages, handler, _) = Create();

        await messages.SendMarketingTemplateAsync(
            "79000000001",
            Promo,
            shareMessageActivity: share,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(share, Body(handler).GetProperty("message_activity_sharing").GetBoolean());
    }

    [Fact]
    public async Task Callback_data_is_written_when_given()
    {
        var (messages, handler, _) = Create();

        await messages.SendMarketingTemplateAsync(
            "79000000001",
            Promo,
            callbackData: "campaign-42",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("campaign-42", Body(handler).GetProperty("biz_opaque_callback_data").GetString());
    }

    [Fact]
    public async Task It_is_paced_per_conversation_like_any_other_send()
    {
        var (messages, _, limiter) = Create();

        await messages.SendMarketingTemplateAsync(
            "79000000001",
            Promo,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(limiter.Requested, r => r.Scope.Budget == RateLimitBudget.PhoneNumberThroughput);
        Assert.Contains(
            limiter.Requested,
            r => r.Scope.Budget == RateLimitBudget.RecipientPair
                 && r.Scope.Key.Contains("79000000001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_template_that_is_not_marketing_is_reported_and_not_retried()
    {
        var (messages, handler, _) = Create(
            """
            {"error":{"message":"(#131055) Method not allowed","type":"OAuthException","code":131055,
              "error_data":{"messaging_product":"whatsapp","details":"Only marketing template messages are supported"},
              "fbtrace_id":"A1"}}
            """,
            HttpStatusCode.BadRequest);

        var exception = await Assert.ThrowsAsync<WhatsAppApiException>(() =>
            messages.SendMarketingTemplateAsync(
                "79000000001",
                Promo,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(WhatsAppErrorCodes.OnlyMarketingTemplatesSupported, exception.Code);
        // Switching to /messages is the caller's routing decision, not a retry.
        Assert.Single(handler.Requests);
    }

    private static JsonElement Body(StubHttpMessageHandler handler) =>
        JsonDocument.Parse(Assert.Single(handler.Bodies)!).RootElement;

    private static (IMessagesApi Messages, StubHttpMessageHandler Handler, RecordingRateLimiter Limiter) Create(
        string response = Accepted,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = StubHttpMessageHandler.Returning(status, response);
        var time = new FakeTimeProvider();
        var limiter = new RecordingRateLimiter(new InMemoryRateLimiter(time));

        var api = new MessagesApi(
            new GraphApiClient(
                new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
                new StubCredentialsProvider(Credentials),
                limiter,
                new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
                time),
            WhatsAppTenant.Default);

        return (api, handler, limiter);
    }
}
