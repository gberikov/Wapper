using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.PhoneNumbers;
using Wapper.RateLimiting;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.PhoneNumbers;

public class PhoneNumbersApiTests
{
    private const string Ok = """{"success":true}""";

    /// <summary>Everything Meta returns for a registered, connected number.</summary>
    private const string Number = """
        {
          "id": "106540352242922",
          "display_phone_number": "+1 631-555-5555",
          "verified_name": "Jasper's Market",
          "status": "CONNECTED",
          "quality_rating": "GREEN",
          "code_verification_status": "VERIFIED",
          "name_status": "APPROVED",
          "new_name_status": "PENDING_REVIEW",
          "throughput": {"level": "HIGH"},
          "messaging_limit_tier": "TIER_100K",
          "platform_type": "CLOUD_API",
          "account_mode": "LIVE",
          "is_official_business_account": true,
          "is_pin_enabled": true,
          "last_onboarded_time": "2023-08-22T19:05:53+0000"
        }
        """;

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
        WhatsAppBusinessAccountId = "102290129340398",
    };

    [Fact]
    public async Task Reading_a_number_asks_for_the_fields_Meta_leaves_out_by_default()
    {
        var (numbers, handler) = Create(Number);

        await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Without an explicit field list Graph answers with the name, the number and its
        // quality, and none of the fields anyone reads a phone number for.
        var query = Assert.Single(handler.Requests).RequestUri!.Query;
        Assert.Contains("status", query, StringComparison.Ordinal);
        Assert.Contains("throughput", query, StringComparison.Ordinal);
        Assert.Contains("messaging_limit_tier", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_a_number_defaults_to_the_tenants_own()
    {
        var (numbers, handler) = Create(Number);

        await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.StartsWith(
            "https://graph.facebook.com/v26.0/106540352242922?",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_another_number_addresses_that_one()
    {
        var (numbers, handler) = Create(Number);

        await numbers.GetAsync("999888777", TestContext.Current.CancellationToken);

        Assert.StartsWith(
            "https://graph.facebook.com/v26.0/999888777?",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_field_of_a_number_is_read()
    {
        var (numbers, _) = Create(Number);

        var number = await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("106540352242922", number.Id);
        Assert.Equal("+1 631-555-5555", number.DisplayPhoneNumber);
        Assert.Equal("Jasper's Market", number.VerifiedName);
        Assert.Equal(PhoneNumberStatus.Connected, number.Status);
        Assert.Equal(PhoneNumberQuality.Green, number.Quality);
        Assert.Equal(CodeVerificationStatus.Verified, number.CodeVerification);
        Assert.Equal(DisplayNameStatus.Approved, number.NameStatus);
        Assert.Equal(DisplayNameStatus.PendingReview, number.NewNameStatus);
        Assert.Equal(MessagingLimitTier.Tier100K, number.MessagingLimit);
        Assert.Equal(PhoneNumberPlatform.CloudApi, number.Platform);
        Assert.Equal(PhoneNumberAccountMode.Live, number.AccountMode);
        Assert.True(number.IsOfficialBusinessAccount);
        Assert.True(number.IsTwoStepPinEnabled);
        // ISO 8601 with a colonless offset, unlike the Unix seconds the webhook uses.
        Assert.Equal(
            new DateTimeOffset(2023, 8, 22, 19, 5, 53, TimeSpan.Zero),
            number.LastOnboardedAt);
    }

    [Fact]
    public async Task Throughput_is_read_from_the_one_field_that_is_an_object()
    {
        var (numbers, _) = Create(Number);

        var number = await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        // 1000 messages a second rather than the 80 a number starts at. Every sibling field
        // is a plain string; this one is an object with a single `level`.
        Assert.Equal(ThroughputLevel.High, number.Throughput);
    }

    [Fact]
    public async Task A_value_this_library_does_not_know_reads_as_unknown_rather_than_throwing()
    {
        var (numbers, _) = Create("""{"id":"1","status":"SOMETHING_NEW","quality_rating":"NA"}""");

        var number = await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PhoneNumberStatus.Unknown, number.Status);
        // "NA" is what a number too new to be rated reports.
        Assert.Equal(PhoneNumberQuality.Unknown, number.Quality);
    }

    [Fact]
    public async Task Listing_reads_every_page()
    {
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.OK, """
                {"data":[{"id":"1"}],
                 "paging":{"cursors":{"after":"CURSOR"},"next":"https://graph.facebook.com/next"}}
                """),
            (HttpStatusCode.OK, """{"data":[{"id":"2"}],"paging":{"cursors":{"after":"CURSOR"}}}"""));

        var found = new List<PhoneNumber>();

        await foreach (var number in CreateWith(handler, Credentials)
            .ListAsync(TestContext.Current.CancellationToken))
        {
            found.Add(number);
        }

        Assert.Equal(["1", "2"], found.Select(n => n.Id));
        // The last page still carries a cursor. Following that rather than `next` would ask
        // for the same page for ever.
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("after=CURSOR", handler.Requests[1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listing_without_a_business_account_id_says_which_setting_is_missing()
    {
        var (numbers, _) = Create(
            """{"data":[]}""",
            Credentials with { WhatsAppBusinessAccountId = null });

        var exception = await Assert.ThrowsAsync<WhatsAppConfigurationException>(async () =>
        {
            await foreach (var _ in numbers.ListAsync(TestContext.Current.CancellationToken))
            {
                // The enumeration throws before it yields anything.
            }
        });

        Assert.Contains("WhatsAppBusinessAccountId", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_a_number_spends_the_account_allowance_not_the_send_throughput()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Number);
        var time = new FakeTimeProvider();
        var limiter = new RecordingRateLimiter(new InMemoryRateLimiter(time));
        var numbers = new PhoneNumbersApi(
            new GraphApiClient(
                new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
                new StubCredentialsProvider(Credentials),
                limiter,
                new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
                time),
            WhatsAppTenant.Default);

        await numbers.GetAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(
            limiter.Requested,
            r => r.Scope.Budget == RateLimitBudget.BusinessAccountRequests
                 && r.Scope.Key == "102290129340398");
        Assert.DoesNotContain(
            limiter.Requested,
            r => r.Scope.Budget == RateLimitBudget.PhoneNumberThroughput);
    }

    [Fact]
    public async Task Setting_a_pin_posts_it_to_the_number()
    {
        var (numbers, handler) = Create(Ok);

        await numbers.SetTwoStepPinAsync("150954", cancellationToken: TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922",
            request.RequestUri!.AbsoluteUri);

        var body = JsonDocument.Parse(Assert.Single(handler.Bodies)!).RootElement;
        Assert.Equal("150954", body.GetProperty("pin").GetString());
        // Nothing else goes up: this endpoint is the phone number node itself, and any other
        // field on it would be an edit nobody asked for.
        Assert.Single(body.EnumerateObject());
    }

    [Theory]
    [InlineData("1234")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    public async Task A_pin_that_is_not_six_digits_never_reaches_Meta(string pin)
    {
        var (numbers, handler) = Create(Ok);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            numbers.SetTwoStepPinAsync(pin, cancellationToken: TestContext.Current.CancellationToken));

        // Meta answers a malformed PIN with a bare code 100 that says nothing about it.
        Assert.Equal("pin", exception.ParamName);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_health_of_a_number_says_what_is_in_the_way_of_a_send()
    {
        var (numbers, handler) = Create("""
            {"health_status":{"can_send_message":"BLOCKED","entities":[
              {"entity_type":"PHONE_NUMBER","id":"106540352242922","can_send_message":"LIMITED",
               "can_receive_call_sip":"AVAILABLE",
               "additional_info":["Your display name has not been approved yet."]},
              {"entity_type":"WABA","id":"102290129340398","can_send_message":"BLOCKED",
               "errors":[{"error_code":141006,"error_description":"There is an error with the payment method.",
                          "possible_solution":"https://example.com/fix"}]},
              {"entity_type":"BUSINESS","id":"1","can_send_message":"AVAILABLE"},
              {"entity_type":"APP","id":"2","can_send_message":"SOMETHING_NEW"}]},"id":"106540352242922"}
            """);

        var health = await numbers.GetHealthAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922?fields=health_status",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
        Assert.Equal(MessagingAvailability.Blocked, health.CanSendMessage);
        Assert.Equal(
            [MessagingAvailability.Limited, MessagingAvailability.Blocked, MessagingAvailability.Available, MessagingAvailability.Unknown],
            health.Entities.Select(entity => entity.CanSendMessage));
        Assert.Equal("Your display name has not been approved yet.", Assert.Single(health.Entities[0].AdditionalInfo));
        Assert.Equal(141006, Assert.Single(health.Entities[1].Errors).Code);
        Assert.Equal("SOMETHING_NEW", health.Entities[3].RawCanSendMessage);
    }

    [Fact]
    public async Task An_answer_without_a_health_status_is_unknown_rather_than_healthy()
    {
        var (numbers, _) = Create("""{"id":"106540352242922"}""");

        var health = await numbers.GetHealthAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(MessagingAvailability.Unknown, health.CanSendMessage);
    }

    [Fact]
    public async Task A_number_s_own_callback_url_is_written_under_webhook_configuration()
    {
        var (numbers, handler) = Create(Ok);
        var ct = TestContext.Current.CancellationToken;

        await numbers.SetWebhookOverrideAsync(
            new Uri("https://acme.example/whatsapp"),
            "verify-me",
            cancellationToken: ct);
        await numbers.RemoveWebhookOverrideAsync("999888777", ct);

        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922",
            handler.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal(
            """{"webhook_configuration":{"override_callback_uri":"https://acme.example/whatsapp","verify_token":"verify-me"}}""",
            handler.Bodies[0]);
        // Removed by an empty address. Leaving the property out would change nothing.
        Assert.Equal(
            "https://graph.facebook.com/v26.0/999888777",
            handler.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Equal(
            """{"webhook_configuration":{"override_callback_uri":""}}""",
            handler.Bodies[1]);
    }

    [Theory]
    [InlineData("""
        {"webhook_configuration":{"phone_number":"https://p.example/","whatsapp_business_account":"https://w.example/",
          "application":"https://a.example/"},"id":"1"}
        """, "https://p.example/", "https://w.example/", "https://a.example/")]
    [InlineData("""
        {"webhook_configuration":{"application":"https://a.example/"},"id":"1"}
        """, null, null, "https://a.example/")]
    [InlineData("""{"id":"1"}""", null, null, null)]
    public async Task Where_a_number_s_webhooks_go_is_read_at_every_level(
        string response,
        string? number,
        string? account,
        string? app)
    {
        var (numbers, handler) = Create(response);

        var callbacks = await numbers.GetWebhookCallbacksAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("?fields=webhook_configuration", Assert.Single(handler.Requests).RequestUri!.Query);
        Assert.Equal(number, callbacks.PhoneNumber?.AbsoluteUri);
        Assert.Equal(account, callbacks.BusinessAccount?.AbsoluteUri);
        Assert.Equal(app, callbacks.Application?.AbsoluteUri);
    }

    [Theory]
    [InlineData("""{"data":[{"is_cart_enabled":false,"is_catalog_visible":true,"id":"727705352028726"}]}""", false, true)]
    // Never touched, or answered in part: Meta's defaults.
    [InlineData("""{"data":[]}""", true, false)]
    [InlineData("""{"data":[{"id":"727705352028726"}]}""", true, false)]
    public async Task Commerce_settings_are_read(string response, bool cart, bool catalog)
    {
        var (numbers, handler) = Create(response);

        var settings = await numbers.GetCommerceSettingsAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(cart, settings.CartEnabled);
        Assert.Equal(catalog, settings.CatalogVisible);
        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922/whatsapp_commerce_settings",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData(true, null, "?is_cart_enabled=true")]
    [InlineData(null, false, "?is_catalog_visible=false")]
    [InlineData(false, true, "?is_cart_enabled=false&is_catalog_visible=true")]
    public async Task Only_the_commerce_settings_given_are_changed(bool? cart, bool? catalog, string query)
    {
        var (numbers, handler) = Create(Ok);

        await numbers.UpdateCommerceSettingsAsync(
            cart,
            catalog,
            "999888777",
            TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v26.0/999888777/whatsapp_commerce_settings", request.RequestUri!.AbsolutePath);
        Assert.Equal(query, request.RequestUri.Query);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task A_blank_number_is_not_taken_for_the_tenant_s_own(string phoneNumberId)
    {
        var (numbers, handler) = Create(Ok);
        var ct = TestContext.Current.CancellationToken;

        // An id lost on the way here must not hide the tenant's catalog or take it offline.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            numbers.UpdateCommerceSettingsAsync(catalogVisible: false, phoneNumberId: phoneNumberId, cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => numbers.DeregisterAsync(phoneNumberId, ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Changing_no_commerce_setting_is_refused()
    {
        var (numbers, handler) = Create(Ok);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            numbers.UpdateCommerceSettingsAsync(cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    private static (IPhoneNumbersApi Numbers, StubHttpMessageHandler Handler) Create(
        string response,
        WhatsAppCredentials? credentials = null)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, response);
        return (CreateWith(handler, credentials ?? Credentials), handler);
    }

    private static IPhoneNumbersApi CreateWith(
        StubHttpMessageHandler handler,
        WhatsAppCredentials credentials)
    {
        var time = new FakeTimeProvider();

        return new PhoneNumbersApi(
            new GraphApiClient(
                new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
                new StubCredentialsProvider(credentials),
                new InMemoryRateLimiter(time),
                new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
                time),
            WhatsAppTenant.Default);
    }
}
