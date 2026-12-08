using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.RateLimiting;
using Wapper.Templates;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.Templates;

/// <summary>
/// Automatic creative optimizations on a template: written as a map, read back as a list of
/// upper-case key–value pairs, and never lost when Meta adds a key.
/// </summary>
public class CreativeFeaturesTests
{
    private const string Created = """{"id":"1387372356726668","status":"PENDING","category":"MARKETING"}""";
    private const string Ok = """{"success":true}""";

    private static readonly WhatsAppCredentials Credentials = new()
    {
        AccessToken = "token-abc",
        PhoneNumberId = "106540352242922",
        WhatsAppBusinessAccountId = "102290129340398",
    };

    private static Template Draft() => new()
    {
        Name = "seasonal_sale",
        Language = "ru",
        Category = TemplateCategory.Marketing,
        Body = new TemplateBody { Text = "Sale!" },
    };

    [Fact]
    public async Task Opting_out_of_everything_writes_every_known_key_as_OPT_OUT()
    {
        var (templates, handler) = Create(Created);

        await templates.CreateAsync(
            Draft() with { CreativeFeatures = CreativeFeatureSet.OptOutAll() },
            cancellationToken: TestContext.Current.CancellationToken);

        var spec = Body(handler).GetProperty("degrees_of_freedom_spec").GetProperty("creative_features_spec");
        Assert.Equal(CreativeFeature.Known.Count, spec.EnumerateObject().Count());

        foreach (var key in CreativeFeature.Known)
        {
            Assert.Equal("OPT_OUT", spec.GetProperty(key).GetProperty("enroll_status").GetString());
        }
    }

    [Fact]
    public async Task Without_creative_features_nothing_is_said_about_them()
    {
        var (templates, handler) = Create(Created);
        var ct = TestContext.Current.CancellationToken;

        await templates.CreateAsync(Draft(), cancellationToken: ct);
        await templates.UpdateAsync("1387372356726668", Draft(), ct);

        foreach (var body in handler.Bodies)
        {
            Assert.DoesNotContain("degrees_of_freedom_spec", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_edit_carries_them_alongside_the_components()
    {
        var (templates, handler) = Create(Ok);

        await templates.UpdateAsync(
            "1387372356726668",
            Draft() with { CreativeFeatures = CreativeFeatureSet.Empty.With(CreativeFeature.ImageTouchups, CreativeFeatureEnrollment.OptIn) },
            TestContext.Current.CancellationToken);

        var body = Body(handler);
        Assert.True(body.TryGetProperty("components", out _));
        Assert.Equal(
            "OPT_IN",
            body.GetProperty("degrees_of_freedom_spec").GetProperty("creative_features_spec")
                .GetProperty("image_touchups").GetProperty("enroll_status").GetString());
    }

    [Fact]
    public async Task Setting_them_alone_leaves_the_components_untouched()
    {
        var (templates, handler) = Create(Ok);

        await templates.SetCreativeFeaturesAsync(
            "1387372356726668",
            CreativeFeatureSet.OptOutAll(),
            TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://graph.facebook.com/v26.0/1387372356726668", request.RequestUri!.AbsoluteUri);

        // Anything else would be a content edit: one a day, and back through review.
        var body = Body(handler);
        Assert.Equal("degrees_of_freedom_spec", Assert.Single(body.EnumerateObject()).Name);
    }

    [Fact]
    public async Task A_read_asks_for_them_and_lowers_the_keys_Meta_sends_in_capitals()
    {
        var (templates, handler) = Create("""
            {"id":"1","name":"seasonal_sale","language":"ru","category":"MARKETING","status":"APPROVED",
             "components":[{"type":"BODY","text":"Sale!"}],
             "degrees_of_freedom_spec":{"creative_features_spec":[
               {"key":"IMAGE_TOUCHUPS","value":{"enroll_status":"OPT_OUT"}},
               {"key":"TEXT_FORMATTING_OPTIMIZATION","value":{"enroll_status":"OPT_IN"}}]}}
            """);

        var template = await templates.GetAsync("1", TestContext.Current.CancellationToken);

        Assert.Contains(
            "degrees_of_freedom_spec",
            Assert.Single(handler.Requests).RequestUri!.Query,
            StringComparison.Ordinal);

        var features = Assert.IsType<CreativeFeatureSet>(template.CreativeFeatures).Features;
        Assert.Equal(CreativeFeatureEnrollment.OptOut, features[CreativeFeature.ImageTouchups]);
        Assert.Equal(CreativeFeatureEnrollment.OptIn, features[CreativeFeature.TextFormattingOptimization]);
    }

    [Fact]
    public async Task Every_key_on_a_live_template_read_is_known_so_opting_out_covers_it()
    {
        // The keys and their order as Meta returned them on a live marketing template in
        // December 2026: four more than its reference lists. A key missing from Known is one
        // OptOutAll would leave switched on.
        string[] live =
        [
            "IMAGE_BRIGHTNESS_AND_CONTRAST", "IMAGE_TOUCHUPS", "ADD_TEXT_OVERLAY", "IMAGE_ANIMATION",
            "IMAGE_BACKGROUND_GEN", "AUTO_PROMOTION_TAG", "TEXT_EXTRACTION_FOR_HEADLINE",
            "TEXT_EXTRACTION_FOR_TAP_TARGET", "PRODUCT_EXTENSIONS", "TEXT_FORMATTING_OPTIMIZATION",
            "HYPERLINK_FORMATTING", "IMAGE_BANNER", "IMAGE_END_CARD", "DYNAMIC_CTA_TEXT",
        ];
        var spec = string.Join(',', live.Select(k => $$$"""{"key":"{{{k}}}","value":{"enroll_status":"OPT_IN"}}"""));
        var (templates, _) = Create($$$"""
            {"id":"1","name":"invitation","language":"ru","category":"MARKETING","status":"APPROVED",
             "components":[{"type":"BODY","text":"Hi"}],
             "degrees_of_freedom_spec":{"creative_features_spec":[{{{spec}}}]}}
            """);

        var template = await templates.GetAsync("1", TestContext.Current.CancellationToken);

        Assert.Equal(CreativeFeature.Known, template.CreativeFeatures!.Features.Keys);
    }

    [Fact]
    public async Task Ad_links_are_read_on_their_own()
    {
        var (templates, handler) = Create("""
            {"ad_id":"120200000000003","ad_adset_id":"120200000000002",
             "ad_campaign_id":"120200000000001","ad_account_id":"act_9","id":"1"}
            """);

        var links = await templates.GetAdLinksAsync("1", TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/v26.0/1", request.RequestUri!.AbsolutePath);
        Assert.Contains("fields=ad_id,ad_adset_id,ad_campaign_id,ad_account_id", request.RequestUri.Query, StringComparison.Ordinal);
        Assert.Equal(
            new TemplateAdLinks
            {
                AdId = "120200000000003",
                AdSetId = "120200000000002",
                CampaignId = "120200000000001",
                AdAccountId = "act_9",
            },
            links);
    }

    [Fact]
    public async Task A_template_without_ad_links_reads_as_all_null()
    {
        var (templates, _) = Create("""{"id":"1"}""");

        var links = await templates.GetAdLinksAsync("1", TestContext.Current.CancellationToken);

        Assert.Equal(new TemplateAdLinks(), links);
    }

    [Fact]
    public async Task A_template_read_does_not_ask_for_ad_links()
    {
        var (templates, handler) = Create("""{"id":"1","name":"n","language":"ru","category":"MARKETING","status":"APPROVED","components":[]}""");

        await templates.GetAsync("1", TestContext.Current.CancellationToken);

        Assert.DoesNotContain("ad_id", Assert.Single(handler.Requests).RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_template_Meta_says_nothing_about_reads_as_null()
    {
        var (templates, _) = Create("""
            {"id":"1","name":"n","language":"ru","category":"UTILITY","status":"APPROVED",
             "components":[{"type":"BODY","text":"b"}]}
            """);

        var template = await templates.GetAsync("1", TestContext.Current.CancellationToken);

        Assert.Null(template.CreativeFeatures);
    }

    [Fact]
    public async Task A_key_Meta_added_after_this_release_survives_the_round_trip()
    {
        var (reader, _) = Create("""
            {"id":"1","name":"n","language":"ru","category":"MARKETING","status":"APPROVED",
             "components":[{"type":"BODY","text":"b"}],
             "degrees_of_freedom_spec":{"creative_features_spec":[
               {"key":"PROFILE_END_CARD","value":{"enroll_status":"OPT_OUT"}},
               {"key":"IMAGE_BANNER","value":{"enroll_status":"SOMETHING_NEW"}}]}}
            """);
        var (writer, handler) = Create(Ok);
        var ct = TestContext.Current.CancellationToken;

        var template = await reader.GetAsync("1", ct);
        await writer.SetCreativeFeaturesAsync("1", template.CreativeFeatures!, ct);

        var spec = Body(handler).GetProperty("degrees_of_freedom_spec").GetProperty("creative_features_spec");
        Assert.Equal("OPT_OUT", spec.GetProperty("profile_end_card").GetProperty("enroll_status").GetString());
        // A status this library cannot name is never written back: Meta keeps its own.
        Assert.False(spec.TryGetProperty("image_banner", out _));
        Assert.Equal(CreativeFeatureEnrollment.Unknown, template.CreativeFeatures!.Features["image_banner"]);
    }

    [Fact]
    public async Task A_set_with_nothing_writable_is_refused_before_the_call()
    {
        var (templates, handler) = Create(Ok);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            templates.SetCreativeFeaturesAsync("1", CreativeFeatureSet.Empty, TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Keys_are_lowered_however_they_are_given()
    {
        var features = CreativeFeatureSet.Empty.With("IMAGE_TOUCHUPS", CreativeFeatureEnrollment.OptOut);

        Assert.Equal(CreativeFeatureEnrollment.OptOut, features.Features["image_touchups"]);
        Assert.Throws<ArgumentException>(() =>
            features.With("image_touchups", CreativeFeatureEnrollment.Unknown));
    }

    [Fact]
    public void The_account_shape_and_the_write_shape_read_the_same()
    {
        var account = CreativeFeatureMapping.FromSpec(JsonDocument.Parse("""
            {"data":[{"creative_features_spec":[{"image_touchups":"OPT_IN","product_extensions":"OPT_OUT"}]}]}
            """).RootElement);
        var written = CreativeFeatureMapping.FromSpec(JsonDocument.Parse("""
            {"creative_features_spec":{"image_touchups":{"enroll_status":"OPT_IN"},"product_extensions":{"enroll_status":"OPT_OUT"}}}
            """).RootElement);

        foreach (var set in new[] { account, written })
        {
            Assert.Equal(CreativeFeatureEnrollment.OptIn, set.Features[CreativeFeature.ImageTouchups]);
            Assert.Equal(CreativeFeatureEnrollment.OptOut, set.Features[CreativeFeature.ProductExtensions]);
        }

        Assert.Empty(CreativeFeatureMapping.FromSpec(JsonDocument.Parse("""{"unexpected":1}""").RootElement).Features);
    }

    private static JsonElement Body(StubHttpMessageHandler handler) =>
        JsonDocument.Parse(Assert.Single(handler.Bodies)!).RootElement;

    private static (ITemplatesApi Templates, StubHttpMessageHandler Handler) Create(string response)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, response);
        var time = new FakeTimeProvider();

        var api = new TemplatesApi(
            new GraphApiClient(
                new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
                new StubCredentialsProvider(Credentials),
                new InMemoryRateLimiter(time),
                new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
                time),
            WhatsAppTenant.Default);

        return (api, handler);
    }
}
