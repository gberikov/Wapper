using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.Media;
using Wapper.Messages;
using Wapper.RateLimiting;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.Messages;

/// <summary>Product messages and carousels, against the JSON in Meta's own pages.</summary>
public class ProductAndCarouselTests
{
    private const string To = "16505551234";

    private static readonly InteractiveHeader Picture =
        InteractiveHeader.FromImage(MediaSource.FromLink(new Uri("https://shop.example/a.jpeg")));

    [Fact]
    public async Task A_product_names_its_catalog()
    {
        await AssertSent(
            (m, ct) => m.SendProductAsync(
                To,
                new ProductMessage { CatalogId = "123", ProductId = "sku-1", Body = "This one?", Footer = "In stock" },
                cancellationToken: ct),
            """
            {"type":"product","body":{"text":"This one?"},"footer":{"text":"In stock"},
             "action":{"catalog_id":"123","product_retailer_id":"sku-1"}}
            """);

        // The only interactive message that needs no body.
        await AssertSent(
            (m, ct) => m.SendProductAsync(
                To,
                new ProductMessage { CatalogId = "123", ProductId = "sku-1" },
                cancellationToken: ct),
            """{"type":"product","action":{"catalog_id":"123","product_retailer_id":"sku-1"}}""");
    }

    [Fact]
    public Task A_product_list_groups_products_in_sections() => AssertSent(
        (m, ct) => m.SendProductListAsync(
            To,
            new ProductListMessage
            {
                CatalogId = "123",
                Header = "Plants",
                Body = "Our picks",
                Footer = "Free delivery",
                Sections =
                [
                    new ProductSection { Title = "Small", ProductIds = ["sku-1", "sku-2"] },
                    new ProductSection { Title = "Large", ProductIds = ["sku-3"] },
                ],
            },
            cancellationToken: ct),
        """
        {"type":"product_list","header":{"type":"text","text":"Plants"},"body":{"text":"Our picks"},
         "footer":{"text":"Free delivery"},
         "action":{"catalog_id":"123","sections":[
           {"title":"Small","product_items":[{"product_retailer_id":"sku-1"},{"product_retailer_id":"sku-2"}]},
           {"title":"Large","product_items":[{"product_retailer_id":"sku-3"}]}]}}
        """);

    [Fact]
    public async Task A_catalog_message_takes_an_optional_thumbnail()
    {
        await AssertSent(
            (m, ct) => m.SendCatalogAsync(
                To,
                new CatalogMessage { Body = "Have a look", ThumbnailProductId = "2lc20305pt", Footer = "Best deals" },
                cancellationToken: ct),
            """
            {"type":"catalog_message","body":{"text":"Have a look"},"footer":{"text":"Best deals"},
             "action":{"name":"catalog_message","parameters":{"thumbnail_product_retailer_id":"2lc20305pt"}}}
            """);

        await AssertSent(
            (m, ct) => m.SendCatalogAsync(To, new CatalogMessage { Body = "Have a look" }, cancellationToken: ct),
            """{"type":"catalog_message","body":{"text":"Have a look"},"action":{"name":"catalog_message"}}""");
    }

    [Fact]
    public Task A_product_carousel_numbers_its_cards() => AssertSent(
        (m, ct) => m.SendProductCarouselAsync(To, Products("abc123xyz", "def456uvw"), cancellationToken: ct),
        """
        {"type":"carousel","body":{"text":"Featured"},"action":{"cards":[
          {"card_index":0,"type":"product","action":{"product_retailer_id":"abc123xyz","catalog_id":"123"}},
          {"card_index":1,"type":"product","action":{"product_retailer_id":"def456uvw","catalog_id":"123"}}]}}
        """);

    [Fact]
    public Task A_carousel_of_links() => AssertSent(
        (m, ct) => m.SendCarouselAsync(
            To,
            Cards(
                Link() with { Body = "Blue" },
                Link() with { Header = InteractiveHeader.FromVideo(MediaSource.FromId("987")) }),
            cancellationToken: ct),
        """
        {"type":"carousel","body":{"text":"Featured"},"action":{"cards":[
          {"card_index":0,"type":"cta_url",
           "header":{"type":"image","image":{"link":"https://shop.example/a.jpeg"}},"body":{"text":"Blue"},
           "action":{"name":"cta_url","parameters":{"display_text":"Buy now","url":"https://shop.example/a"}}},
          {"card_index":1,"type":"cta_url",
           "header":{"type":"video","video":{"id":"987"}},
           "action":{"name":"cta_url","parameters":{"display_text":"Buy now","url":"https://shop.example/a"}}}]}}
        """);

    [Fact]
    public Task A_carousel_of_quick_replies() => AssertSent(
        (m, ct) => m.SendCarouselAsync(To, Cards(Replies("a"), Replies("b")), cancellationToken: ct),
        """
        {"type":"carousel","body":{"text":"Featured"},"action":{"cards":[
          {"card_index":0,"type":"cta_url",
           "header":{"type":"image","image":{"link":"https://shop.example/a.jpeg"}},
           "action":{"buttons":[{"type":"quick_reply","quick_reply":{"id":"a","title":"Learn more"}}]}},
          {"card_index":1,"type":"cta_url",
           "header":{"type":"image","image":{"link":"https://shop.example/a.jpeg"}},
           "action":{"buttons":[{"type":"quick_reply","quick_reply":{"id":"b","title":"Learn more"}}]}}]}}
        """);

    [Fact]
    public async Task They_go_to_a_business_scoped_user_id_and_quote_like_any_message()
    {
        var (messages, handler) = Create();

        await messages.SendProductAsync(
            "US.13491208655302741918",
            new ProductMessage { CatalogId = "123", ProductId = "sku-1" },
            replyToMessageId: "wamid.1",
            callbackData: "order-7",
            cancellationToken: TestContext.Current.CancellationToken);

        var body = Body(handler);
        Assert.Equal("US.13491208655302741918", body.GetProperty("recipient").GetString());
        Assert.False(body.TryGetProperty("to", out _));
        Assert.Equal("wamid.1", body.GetProperty("context").GetProperty("message_id").GetString());
        Assert.Equal("order-7", body.GetProperty("biz_opaque_callback_data").GetString());
    }

    public static TheoryData<string, Action> Refused() => new()
    {
        { "catalog id", () => new ProductMessage { CatalogId = " ", ProductId = "1" }.ToPayload() },
        { "product id", () => new ProductMessage { CatalogId = "1", ProductId = "" }.ToPayload() },
        { "footer", () => new ProductMessage { CatalogId = "1", ProductId = "1", Footer = Text(61) }.ToPayload() },

        { "header", () => (List(Section(1)) with { Header = "" }).ToPayload() },
        { "text header", () => (List(Section(1)) with { Header = Text(61) }).ToPayload() },
        { "body", () => (List(Section(1)) with { Body = "" }).ToPayload() },
        { "has 0", () => List().ToPayload() },
        { "has 31", () => List(Section(15, "A"), Section(16, "B")).ToPayload() },
        { "Section 2 has no products", () => List(Section(1, "A"), Section(0, "B")).ToPayload() },
        { "title of section 2", () => List(Section(1, "A"), Section(1)).ToPayload() },
        { "title of section 1", () => List(Section(1, Text(25))).ToPayload() },
        { "product 2 of section 1", () => List(new ProductSection { ProductIds = ["1", " "] }).ToPayload() },

        { "body", () => new CatalogMessage { Body = " " }.ToPayload() },
        { "body", () => new CatalogMessage { Body = Text(1025) }.ToPayload() },
        { "thumbnail", () => new CatalogMessage { Body = "b", ThumbnailProductId = "" }.ToPayload() },

        { "has 1", () => Products("1").ToPayload() },
        { "has 11", () => Products([.. Enumerable.Repeat("1", 11)]).ToPayload() },
        { "product 2", () => Products("1", "").ToPayload() },
        { "catalog id", () => (Products("1", "2") with { CatalogId = "" }).ToPayload() },

        { "has 1", () => Cards(Link()).ToPayload() },
        { "has 11", () => Cards([.. Enumerable.Repeat(Link(), 11)]).ToPayload() },
        { "body", () => (Cards(Link(), Link()) with { Body = Text(1025) }).ToPayload() },
        { "'text'", () => Cards(Link(), Link() with { Header = InteractiveHeader.FromText("a") }).ToPayload() },
        { "card 2", () => Cards(Link(), Link() with { Body = Text(161) }).ToPayload() },
        { "line breaks", () => Cards(Link(), Link() with { Body = "a\nb\nc\nd" }).ToPayload() },
        { "button of card 1", () => Cards(Link() with { ButtonText = Text(21) }, Link()).ToPayload() },
        { "title of button 1", () => Cards(Replies("a", Text(21)), Replies("b")).ToPayload() },
        { "id of button 1", () => Cards(Replies(Text(257)), Replies("b")).ToPayload() },
        { "id of button 1", () => Cards(Replies(""), Replies("b")).ToPayload() },
        { "title of button 1 of card 2", () => Cards(Replies("a"), Replies("b", "")).ToPayload() },
        { "title of button 1 of card 2", () => Cards(Replies("a"), Replies("b", " ")).ToPayload() },
        { "line breaks", () => Cards(Link(), Link() with { Body = "a\rb\rc\rd" }).ToPayload() },
        { "link of card 2", () => Cards(Link(), Link() with { Url = Relative }).ToPayload() },
        { "link of", () => new CallToActionMessage { Body = "b", ButtonText = "t", Url = Relative }.ToPayload() },

        // Half a link, neither, both, and cards that do not match.
        { "one of the two", () => Cards(Link() with { Url = null }, Link()).ToPayload() },
        { "one of the two", () => Cards(Link() with { ButtonText = null }, Link()).ToPayload() },
        { "one of the two", () => Cards(new CarouselCard { Header = Picture, Buttons = [] }, Link()).ToPayload() },
        { "one of the two", () => Cards(Link() with { Buttons = Replies("a").Buttons }, Link()).ToPayload() },
        { "card 2 differs", () => Cards(Link(), Replies("a")).ToPayload() },
        {
            "card 2 differs",
            () => Cards(
                Replies("a"),
                Replies("b") with { Buttons = [.. Replies("b").Buttons!, .. Replies("c").Buttons!] }).ToPayload()
        },
    };

    [Theory]
    [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
    public void What_Meta_would_refuse_is_named_before_the_send(string named, Action map)
    {
        var thrown = Assert.Throws<ArgumentException>(map);

        Assert.Contains(named, thrown.Message, StringComparison.Ordinal);
        Assert.Equal("message", thrown.ParamName);
    }

    [Fact]
    public void Everything_at_its_limit_is_accepted()
    {
        List(Section(15, Text(24)), Section(15, "B")).ToPayload();
        (List(Section(30)) with { Header = Text(60), Footer = Text(60) }).ToPayload();
        new CatalogMessage { Body = Text(1024), Footer = Text(60) }.ToPayload();
        Products([.. Enumerable.Repeat("1", 10)]).ToPayload();

        var link = Link() with { Body = Text(154) + "\r\na\r\nb", ButtonText = Text(20) };
        (Cards([.. Enumerable.Repeat(link, 10)]) with { Body = Text(1024) }).ToPayload();
        Cards(Replies(Text(256), Text(20)), Replies("b")).ToPayload();
    }

    private static readonly Uri Relative = new("products/123", UriKind.Relative);

    private static string Text(int length) => new('x', length);

    private static ProductSection Section(int products, string? title = null) => new()
    {
        Title = title,
        ProductIds = [.. Enumerable.Range(1, products).Select(i => $"sku-{i}")],
    };

    private static ProductListMessage List(params ProductSection[] sections) => new()
    {
        CatalogId = "123",
        Header = "Plants",
        Body = "Our picks",
        Sections = sections,
    };

    private static ProductCarouselMessage Products(params string[] ids) =>
        new() { Body = "Featured", CatalogId = "123", ProductIds = ids };

    private static CarouselMessage Cards(params CarouselCard[] cards) =>
        new() { Body = "Featured", Cards = cards };

    private static CarouselCard Link() => new()
    {
        Header = Picture,
        ButtonText = "Buy now",
        Url = new Uri("https://shop.example/a"),
    };

    private static CarouselCard Replies(string id, string title = "Learn more") => new()
    {
        Header = Picture,
        Buttons = [new ReplyButton { Id = id, Title = title }],
    };

    private static async Task AssertSent(
        Func<IMessagesApi, CancellationToken, Task<SentMessage>> send,
        string interactive)
    {
        var (messages, handler) = Create();

        await send(messages, TestContext.Current.CancellationToken);

        var body = Body(handler);
        Assert.Equal("interactive", body.GetProperty("type").GetString());
        var sent = body.GetProperty("interactive");
        Assert.True(
            JsonElement.DeepEquals(JsonDocument.Parse(interactive).RootElement, sent),
            $"Sent instead: {sent}");
    }

    private static JsonElement Body(StubHttpMessageHandler handler) =>
        JsonDocument.Parse(Assert.Single(handler.Bodies)!).RootElement;

    private static (IMessagesApi Messages, StubHttpMessageHandler Handler) Create()
    {
        var time = new FakeTimeProvider();
        var handler = StubHttpMessageHandler.Returning(
            HttpStatusCode.OK,
            """{"messaging_product":"whatsapp","messages":[{"id":"wamid.HBgL"}]}""");

        return (
            new MessagesApi(
                new GraphApiClient(
                    new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
                    new StubCredentialsProvider(new WhatsAppCredentials
                    {
                        AccessToken = "token-abc",
                        PhoneNumberId = "106540352242922",
                    }),
                    new InMemoryRateLimiter(time),
                    new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
                    time),
                WhatsAppTenant.Default),
            handler);
    }
}