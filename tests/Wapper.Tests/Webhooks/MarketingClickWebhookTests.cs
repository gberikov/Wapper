using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// Clicks on marketing messages sent through the Marketing Messages API, which arrive as
/// <c>user_actions</c> on the <c>messages</c> field.
/// </summary>
public class MarketingClickWebhookTests
{
    private static string Delivery(string action) => $$"""
        {"object":"whatsapp_business_account","entry":[{"id":"102290129340398","time":1764612000,"changes":[{
          "value":{"messaging_product":"whatsapp",
            "metadata":{"display_phone_number":"15550783881","phone_number_id":"106540352242922"},
            "user_actions":[{{action}}]},
          "field":"messages"}]}]}
        """;

    [Fact]
    public void Meta_s_sample_reads_as_a_typed_click()
    {
        var body = Delivery("""
            {"action_type":"marketing_messages_link_click","timestamp":"1764612345",
             "marketing_messages_link_click_data":{"click_component":"cta","product_id":"sku_1",
               "click_id":"click_9","tracking_token":"tok"}}
            """);

        var click = Assert.IsType<MarketingLinkClicked>(Assert.Single(WhatsAppWebhookParser.Parse(body)));

        Assert.Equal("106540352242922", click.PhoneNumberId);
        Assert.Equal("102290129340398", click.BusinessAccountId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764612345), click.Timestamp);
        Assert.Equal(MarketingClickComponent.CallToAction, click.Component);
        Assert.Equal("cta", click.RawComponent);
        Assert.Equal("click_9", click.ClickId);
        Assert.Equal("sku_1", click.ProductId);
        Assert.Equal("tok", click.TrackingToken);
    }

    [Fact]
    public void A_body_click_with_a_numeric_timestamp_and_nothing_optional_still_reads()
    {
        var body = Delivery("""
            {"action_type":"marketing_messages_link_click","timestamp":1764612345,
             "marketing_messages_link_click_data":{"click_component":"body"}}
            """);

        var click = Assert.IsType<MarketingLinkClicked>(Assert.Single(WhatsAppWebhookParser.Parse(body)));

        Assert.Equal(MarketingClickComponent.Body, click.Component);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764612345), click.Timestamp);
        Assert.Null(click.ClickId);
    }

    [Fact]
    public void Another_action_type_is_reported_with_its_body()
    {
        var body = Delivery("""{"action_type":"something_new","timestamp":"1764612345"}""");

        var unknown = Assert.IsType<UnknownEvent>(Assert.Single(WhatsAppWebhookParser.Parse(body)));

        Assert.Equal("messages", unknown.Field);
        Assert.Contains("something_new", unknown.Json, StringComparison.Ordinal);
        Assert.Equal("106540352242922", unknown.PhoneNumberId);
    }
}
