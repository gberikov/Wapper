using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wapper.Accounts;
using Wapper.Internal;
using Wapper.PhoneNumbers;
using Wapper.RateLimiting;
using Wapper.Templates;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.Accounts;

/// <summary>
/// Subscribing the app to an account's webhooks. Easy to forget and impossible to debug: the
/// endpoint can be configured, reachable and correctly signed and still receive nothing.
/// </summary>
public class AccountApiTests
{
    private const string Ok = """{"success":true}""";

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
        WhatsAppBusinessAccountId = "102290129340398",
    };

    [Fact]
    public async Task Subscribing_posts_to_the_account_with_nothing_to_say()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Ok);

        await CreateAccount(handler).SubscribeAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://graph.facebook.com/v26.0/102290129340398/subscribed_apps",
            request.RequestUri!.AbsoluteUri);
        // Meta subscribes whichever app the token belongs to; there is nothing to send.
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task Every_field_of_the_account_is_asked_for_and_read()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """
            {"id":"102290129340398","name":"Lucky Shrub","timezone_id":"1","message_template_namespace":"ns_1",
             "account_review_status":"APPROVED","business_verification_status":"PENDING_NEED_MORE_INFO",
             "country":"KZ","ownership_type":"ON_BEHALF_OF","primary_business_location":"KZ"}
            """);

        var account = await CreateAccount(handler).GetAsync(TestContext.Current.CancellationToken);

        // Graph answers a bare read with little more than the id.
        Assert.Equal(
            "https://graph.facebook.com/v26.0/102290129340398?fields=id,name,timezone_id," +
            "message_template_namespace,account_review_status,business_verification_status," +
            "country,ownership_type,primary_business_location",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
        Assert.Equal(
            new WhatsAppAccount
            {
                Id = "102290129340398",
                Name = "Lucky Shrub",
                TimeZoneId = "1",
                MessageTemplateNamespace = "ns_1",
                ReviewStatus = AccountReviewStatus.Approved,
                RawReviewStatus = "APPROVED",
                BusinessVerificationStatus = BusinessVerificationStatus.PendingNeedMoreInfo,
                RawBusinessVerificationStatus = "PENDING_NEED_MORE_INFO",
                Country = "KZ",
                OwnershipType = AccountOwnershipType.OnBehalfOf,
                RawOwnershipType = "ON_BEHALF_OF",
                PrimaryBusinessLocation = "KZ",
            },
            account);
    }

    [Fact]
    public async Task An_account_status_this_library_does_not_know_keeps_what_Meta_wrote()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.OK,
            """{"id":"1","account_review_status":"SOMETHING_NEW"}""");

        var account = await CreateAccount(handler).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AccountReviewStatus.Unknown, account.ReviewStatus);
        Assert.Equal("SOMETHING_NEW", account.RawReviewStatus);
        Assert.Equal(BusinessVerificationStatus.Unknown, account.BusinessVerificationStatus);
        Assert.Null(account.RawBusinessVerificationStatus);
    }

    [Fact]
    public async Task Unsubscribing_deletes_the_same_edge()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Ok);

        await CreateAccount(handler).UnsubscribeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, Assert.Single(handler.Requests).Method);
    }

    [Fact]
    public async Task The_subscribed_apps_are_read_out_of_the_wrapper_Meta_puts_them_in()
    {
        const string Body = """
            {"data":[{"whatsapp_business_api_data":{"id":"app-1","name":"Orders","link":"https://x"}}]}
            """;
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Body);

        var apps = await CreateAccount(handler)
            .GetSubscribedAppsAsync(TestContext.Current.CancellationToken);

        var app = Assert.Single(apps);
        Assert.Equal("app-1", app.Id);
        Assert.Equal("Orders", app.Name);
        Assert.Equal("https://x", app.Link);
        Assert.Null(app.OverrideCallbackUrl);
    }

    [Fact]
    public async Task An_account_s_own_callback_url_is_set_on_the_subscription_and_read_back_from_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = StubHttpMessageHandler.Sequence(
            (HttpStatusCode.OK, Ok),
            (HttpStatusCode.OK, """
                {"data":[{"whatsapp_business_api_data":{"id":"app-1"},
                          "override_callback_uri":"https://acme.example/whatsapp"}]}
                """));
        var account = CreateAccount(handler);

        await account.SubscribeAsync(new Uri("https://acme.example/whatsapp"), "verify-me", ct);
        var app = Assert.Single(await account.GetSubscribedAppsAsync(ct));

        Assert.EndsWith("/102290129340398/subscribed_apps", handler.Requests[0].RequestUri!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(
            """{"override_callback_uri":"https://acme.example/whatsapp","verify_token":"verify-me"}""",
            handler.Bodies[0]);
        Assert.Equal(new Uri("https://acme.example/whatsapp"), app.OverrideCallbackUrl);
    }

    [Theory]
    [InlineData("http://acme.example/whatsapp", "t", "callbackUrl")]
    [InlineData("/whatsapp", "t", "callbackUrl")]
    [InlineData(null, "t", "callbackUrl")]
    [InlineData("https://acme.example/whatsapp", " ", "verifyToken")]
    public async Task A_callback_url_Meta_would_refuse_never_reaches_it(string? url, string token, string parameter)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Ok);
        // Null stands for one character over the 200 Meta takes.
        var callback = new Uri(url ?? "https://acme.example/".PadRight(201, 'a'), UriKind.RelativeOrAbsolute);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateAccount(handler).SubscribeAsync(callback, token, TestContext.Current.CancellationToken));

        Assert.Equal(parameter, exception.ParamName);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Subscribing_without_a_business_account_id_says_which_setting_is_missing()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Ok);
        var account = CreateAccount(handler, Credentials with { WhatsAppBusinessAccountId = null });

        var exception = await Assert.ThrowsAsync<WhatsAppConfigurationException>(() =>
            account.SubscribeAsync(TestContext.Current.CancellationToken));

        Assert.Contains("WhatsAppBusinessAccountId", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Account_calls_spend_the_account_allowance()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Ok);
        var time = new FakeTimeProvider();
        var limiter = new RecordingRateLimiter(new InMemoryRateLimiter(time));
        var account = new WhatsAppAccountApi(Graph(handler, Credentials, time, limiter), WhatsAppTenant.Default);

        await account.SubscribeAsync(TestContext.Current.CancellationToken);

        Assert.Contains(
            limiter.Requested,
            r => r.Scope.Budget == RateLimitBudget.BusinessAccountRequests);
    }

    [Fact]
    public async Task An_explicit_success_false_is_reported_rather_than_swallowed()
    {
        // A subscription that silently never happened is undebuggable: the endpoint looks
        // healthy and simply receives nothing.
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"success":false}""");

        var exception = await Assert.ThrowsAsync<WhatsAppException>(() =>
            CreateAccount(handler).SubscribeAsync(TestContext.Current.CancellationToken));

        Assert.Contains("success", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_account_group_is_resolvable_on_its_own()
    {
        var services = new ServiceCollection();
        services.AddWhatsApp(options =>
        {
            options.AccessToken = "token";
            options.PhoneNumberId = "111";
        });

        Assert.NotNull(services.BuildServiceProvider().GetRequiredService<IWhatsAppAccountApi>());
    }

    [Fact]
    public async Task Marketing_messages_settings_are_read_in_one_call()
    {
        // The account shape Meta documents for degrees_of_freedom_spec, which is neither the
        // shape a template reads back in nor the one it is written in.
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """
            {"marketing_messages_onboarding_status":"ONBOARDED",
             "disable_marketing_messages_on_cloud_api":true,
             "degrees_of_freedom_spec":{"data":[{"creative_features_spec":[
               {"image_touchups":"OPT_IN","text_formatting_optimization":"OPT_OUT"}]}]},
             "id":"102290129340398"}
            """);

        var settings = await CreateAccount(handler)
            .GetMarketingMessagesSettingsAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://graph.facebook.com/v26.0/102290129340398?fields=marketing_messages_onboarding_status," +
            "disable_marketing_messages_on_cloud_api,degrees_of_freedom_spec",
            request.RequestUri!.AbsoluteUri);

        Assert.Equal(MarketingMessagesOnboardingStatus.Onboarded, settings.OnboardingStatus);
        Assert.True(settings.MarketingDisabledOnCloudApi);
        Assert.Equal(CreativeFeatureEnrollment.OptIn, settings.CreativeFeatures.Features[CreativeFeature.ImageTouchups]);
        Assert.Equal(
            CreativeFeatureEnrollment.OptOut,
            settings.CreativeFeatures.Features[CreativeFeature.TextFormattingOptimization]);
    }

    [Fact]
    public async Task An_onboarding_status_Meta_added_later_keeps_its_name()
    {
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.OK,
            """{"marketing_messages_onboarding_status":"PENDING_SOMETHING_NEW","id":"1"}""");

        var settings = await CreateAccount(handler)
            .GetMarketingMessagesSettingsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(MarketingMessagesOnboardingStatus.Unknown, settings.OnboardingStatus);
        Assert.Equal("PENDING_SOMETHING_NEW", settings.RawOnboardingStatus);
        Assert.Null(settings.MarketingDisabledOnCloudApi);
        Assert.Empty(settings.CreativeFeatures.Features);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Marketing_on_the_Cloud_API_is_switched_on_the_account_itself(bool disabled)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"id":"102290129340398"}""");

        await CreateAccount(handler).SetMarketingDisabledOnCloudApiAsync(
            disabled,
            TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://graph.facebook.com/v26.0/102290129340398", request.RequestUri!.AbsoluteUri);
        Assert.Equal(
            $$"""{"disable_marketing_messages_on_cloud_api":{{(disabled ? "true" : "false")}}}""",
            Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task Account_creative_features_are_written_as_the_map_Meta_takes()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"id":"102290129340398"}""");

        await CreateAccount(handler).SetCreativeFeaturesAsync(
            CreativeFeatureSet.OptOutAll(),
            TestContext.Current.CancellationToken);

        using var body = System.Text.Json.JsonDocument.Parse(Assert.Single(handler.Bodies)!);
        var spec = body.RootElement.GetProperty("degrees_of_freedom_spec").GetProperty("creative_features_spec");
        Assert.Equal(
            "OPT_OUT",
            spec.GetProperty(CreativeFeature.ProductExtensions).GetProperty("enroll_status").GetString());
        Assert.Equal(
            "https://graph.facebook.com/v26.0/102290129340398",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
    }

    private static IWhatsAppAccountApi CreateAccount(
        StubHttpMessageHandler handler,
        WhatsAppCredentials? credentials = null)
    {
        var time = new FakeTimeProvider();

        return new WhatsAppAccountApi(
            Graph(handler, credentials ?? Credentials, time, new InMemoryRateLimiter(time)),
            WhatsAppTenant.Default);
    }

    internal static GraphApiClient Graph(
        StubHttpMessageHandler handler,
        WhatsAppCredentials credentials,
        FakeTimeProvider time,
        IWhatsAppRateLimiter limiter) =>
        new(
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            new StubCredentialsProvider(credentials),
            limiter,
            new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
            time);
}

/// <summary>
/// The key Meta encrypts a Flow endpoint's traffic with. A Flow that has an endpoint will not
/// run until one is uploaded.
/// </summary>
public class BusinessEncryptionTests
{
    private const string PemKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8A
        -----END PUBLIC KEY-----
        """;

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
    };

    [Fact]
    public async Task Uploading_the_key_sends_it_as_form_data()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"success":true}""");

        await CreateApi(handler).SetEncryptionKeyAsync(
            PemKey,
            cancellationToken: TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://graph.facebook.com/v26.0/106540352242922/whatsapp_business_encryption",
            request.RequestUri!.AbsoluteUri);
        Assert.Equal(
            "application/x-www-form-urlencoded",
            request.Content!.Headers.ContentType!.MediaType);

        // PEM is newlines and all, so the encoding has to survive them.
        var body = Assert.Single(handler.Bodies)!;
        Assert.StartsWith("business_public_key=", body, StringComparison.Ordinal);
        Assert.Equal(PemKey, Uri.UnescapeDataString(body["business_public_key=".Length..]));
    }

    [Fact]
    public async Task Reading_the_key_unwraps_the_one_element_array()
    {
        const string Body = """
            {"data":[{"business_public_key":"KEY","business_public_key_signature_status":"VALID"}]}
            """;
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, Body);

        var key = await CreateApi(handler)
            .GetEncryptionKeyAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("KEY", key!.PublicKey);
        Assert.Equal("VALID", key.SignatureStatus);
    }

    [Fact]
    public async Task A_number_with_no_key_reads_back_as_nothing_rather_than_failing()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"data":[]}""");

        Assert.Null(await CreateApi(handler)
            .GetEncryptionKeyAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private static IPhoneNumbersApi CreateApi(StubHttpMessageHandler handler)
    {
        var time = new FakeTimeProvider();

        return new PhoneNumbersApi(
            AccountApiTests.Graph(handler, Credentials, time, new InMemoryRateLimiter(time)),
            WhatsAppTenant.Default);
    }
}
