using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Wapper.Internal;
using Wapper.Media;
using Wapper.Messages;
using Wapper.RateLimiting;
using Wapper.Templates;
using Wapper.Tests.Fakes;

namespace Wapper.Tests.Templates;

/// <summary>
/// Carousel, limited-time offer and product templates, against the JSON in Meta's own pages.
/// </summary>
public class MarketingTemplateTests
{
    private const string Offer = "limited-time offer";
    private const string MediaCards = "media cards";
    private const string ProductCards = "product cards";
    private const string OneProduct = "one product";
    private const string ProductList = "product list";
    private const string Catalog = "catalog";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Kinds => [Offer, MediaCards, ProductCards, OneProduct, ProductList, Catalog];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Is_created_as_Meta_documents_it(string kind)
    {
        var (template, components, _, _) = Example(kind);
        var (templates, _, handler) = Create("""{"id":"1","status":"PENDING","category":"MARKETING"}""");

        await templates.CreateAsync(template, cancellationToken: Token);

        AssertJson(components, Body(handler).GetProperty("components"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Is_read_and_written_back_without_a_change(string kind)
    {
        var (_, components, _, _) = Example(kind);

        var template = await Read(components);
        Assert.Empty(template.UnknownComponents);

        var (editor, _, handler) = Create("""{"success":true}""");
        await editor.UpdateAsync("1", template, Token);

        AssertJson(components, Body(handler).GetProperty("components"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Is_sent_as_Meta_documents_it(string kind)
    {
        var (_, _, values, sent) = Example(kind);

        var (_, messages, handler) = Create(Sent);
        await messages.SendTemplateAsync("16505551234", values, cancellationToken: Token);
        AssertJson(sent, Body(handler).GetProperty("template").GetProperty("components"));

        // The Marketing Messages API takes the same template.
        (_, messages, handler) = Create(Sent);
        await messages.SendMarketingTemplateAsync("16505551234", values, cancellationToken: Token);
        AssertJson(sent, Body(handler).GetProperty("template").GetProperty("components"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Values_that_fit_raise_nothing(string kind)
    {
        var (template, _, values, _) = Example(kind);

        Assert.Empty(template.Validate(values));
    }

    [Fact]
    public async Task A_catalog_button_without_a_thumbnail_sends_no_parameters()
    {
        var (_, messages, handler) = Create(Sent);
        var values = Values(TemplateComponent.CatalogButton(0));

        await messages.SendTemplateAsync("16505551234", values, cancellationToken: Token);

        AssertJson(
            """[{"type":"button","sub_type":"CATALOG","index":"0"}]""",
            Body(handler).GetProperty("template").GetProperty("components"));

        var template = Example(Catalog).Template with { Body = new TemplateBody { Text = "b" } };
        Assert.Empty(template.Validate(values));
        Assert.Empty(template.Validate(Values()));
    }

    [Theory]
    [InlineData("""{"type":"BUTTONS","buttons":[{"type":"HOLOGRAM","text":"Wave","beam":7}]}""")]
    [InlineData("""{"type":"HOLOGRAM","beam":7}""")]
    [InlineData("""{"type":"HEADER","format":"GIF","beam":7}""")]
    [InlineData("""{"type":"BODY","text":"b","beam":7}""")]
    [InlineData("""{"type":"BODY","text":"b","example":{"beam":7}}""")]
    [InlineData("""{"type":"BUTTONS","buttons":[{"type":"SPM","text":"View","beam":7}]}""")]
    [InlineData("""{"type":"HEADER","format":"PRODUCT"},{"type":"HEADER","format":"PRODUCT","beam":7}""")]
    [InlineData("""{"type":"BUTTONS","buttons":[null]},{"beam":7}""")]
    [InlineData("""null,{"beam":7}""")]
    public async Task A_card_with_something_new_keeps_the_whole_carousel(string part)
    {
        var template = await Read(
            """
            [{"type":"BODY","text":"b"},
             {"type":"CAROUSEL","cards":[{"components":[{"type":"HEADER","format":"PRODUCT"}]},
                                         {"components":[{"type":"HEADER","format":"PRODUCT"},PART]}]}]
            """.Replace("PART", part, StringComparison.Ordinal));

        Assert.Empty(template.Cards);
        Assert.Equal("CAROUSEL", Assert.Single(template.UnknownComponents));
        Assert.Contains("\"beam\":7", Assert.Single(template.UnknownComponentsJson), StringComparison.Ordinal);
        await AssertUpdateRefused(template);

        // What its cards take is not known, so nothing can be said against the values.
        Assert.Empty(template.Validate(Values(TemplateComponent.Carousel(new TemplateCardValues()))));
    }

    [Theory]
    [InlineData("""{"type":"CAROUSEL","cards":[null]}""")]
    [InlineData("""{"type":"CAROUSEL","cards":[{"components":[{"type":"HEADER","format":"PRODUCT"}],"beam":7}]}""")]
    [InlineData("""{"type":"CAROUSEL","beam":7,"cards":[{"components":[{"type":"HEADER","format":"PRODUCT"}]}]}""")]
    [InlineData("""{"type":"CAROUSEL","cards":"none"}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER","limited_time_offer":{"text":"t","beam":7}}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER","beam":7,"limited_time_offer":{"text":"t"}}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER","limited_time_offer":{"has_expiration":true}}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER","limited_time_offer":{"text":"t","has_expiration":"yes"}}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER","limited_time_offer":"t"}""")]
    [InlineData("""{"type":"LIMITED_TIME_OFFER"}""")]
    public async Task A_part_that_cannot_be_read_in_full_is_kept_as_it_came(string component)
    {
        var template = await Read($$"""[{"type":"BODY","text":"b"},{{component}}]""");

        Assert.Empty(template.Cards);
        Assert.Null(template.LimitedTimeOffer);
        Assert.Single(template.UnknownComponents);
        AssertJson(component, JsonDocument.Parse(Assert.Single(template.UnknownComponentsJson)).RootElement);
        await AssertUpdateRefused(template);
    }

    [Fact]
    public async Task A_header_of_an_unknown_format_is_not_lost()
    {
        var template = await Read(
            """
            [{"type":"HEADER","format":"GIF","example":{"header_handle":["4::aW"]}},
             {"type":"BODY","text":"b"}]
            """);

        Assert.Null(template.Header);
        Assert.Equal("HEADER", Assert.Single(template.UnknownComponents));
        Assert.Contains("GIF", Assert.Single(template.UnknownComponentsJson), StringComparison.Ordinal);
        await AssertUpdateRefused(template);
    }

    [Theory]
    [InlineData("\"Pablo\"", "Pablo")]
    [InlineData("""["Pablo","10OFF"]""", "Pablo,10OFF")]
    [InlineData("""[["Pablo","10OFF"]]""", "Pablo,10OFF")]
    [InlineData("""[["Pablo",7]]""", "Pablo")]
    [InlineData("[]", "")]
    [InlineData("""{"a":[1]}""", "")]
    public async Task Body_samples_are_read_in_every_shape(string samples, string expected)
    {
        var template = await Read($$$"""[{"type":"BODY","text":"b","example":{"body_text":{{{samples}}}}}]""");

        Assert.Equal(expected, string.Join(',', template.Body.Examples.Select(e => e.Value)));
    }

    public static TheoryData<string, Func<Template>> Refused => new()
    {
        { "2 to 10 cards", () => Carousel(Card()) },
        { "2 to 10 cards", () => Carousel([.. Enumerable.Repeat(Card(), 11)]) },
        { "only a body", () => Carousel(Card(), Card()) with { Footer = "f" } },
        { "only a body", () => Carousel(Card(), Card()) with { Header = TemplateHeader.FromImage("h") } },
        { "only a body", () => Carousel(Card(), Card()) with { Buttons = [TemplateButton.QuickReply("q")] } },
        { "only a body", () => Carousel(Card(), Card()) with { LimitedTimeOffer = new() { Text = "t" } } },
        { "Location", () => Carousel(
            Card() with { Header = TemplateHeader.FromLocation() },
            Card() with { Header = TemplateHeader.FromLocation() }) },
        { "Card 1 differs", () => Carousel(Card(), Card() with { Header = TemplateHeader.FromVideo("h") }) },
        { "Card 1 differs", () => Carousel(Card(), Card() with { Body = new TemplateBody { Text = "b" } }) },
        { "Card 2 differs", () => Carousel(Card(), Card(), Card() with { Buttons = [] }) },
        { "only a body", () => Carousel(Card(), Card()) with { CodeExpirationMinutes = 5 } },
        { "no footer", () => Example(Offer).Template with { Footer = "f" } },
        { "no footer", () => Example(Offer).Template with { CodeExpirationMinutes = 5 } },
        { "Text", () => Example(Offer).Template with { Header = TemplateHeader.FromText("t") } },
        { "filed as Utility", () => Carousel(Card(), Card()) with { Category = TemplateCategory.Utility } },
        { "filed as Utility", () => Example(Offer).Template with { Category = TemplateCategory.Utility } },
        { "filed as Utility", () => Example(OneProduct).Template with { Category = TemplateCategory.Utility } },
        { "filed as Utility", () => Example(ProductList).Template with { Category = TemplateCategory.Utility } },
        { "filed as Utility", () => Example(Catalog).Template with { Category = TemplateCategory.Utility } },
    };

    [Theory]
    [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
    public async Task A_structure_Meta_refuses_is_not_sent(string reason, Func<Template> template)
    {
        var (templates, _, handler) = Create("{}");

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            templates.CreateAsync(template(), cancellationToken: Token));

        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Ten_cards_are_created_and_an_edit_does_not_look_at_the_category()
    {
        var ten = Carousel([.. Enumerable.Repeat(Card(), 10)]);
        var (templates, _, _) = Create("""{"id":"1","status":"PENDING","category":"MARKETING"}""");
        await templates.CreateAsync(ten, cancellationToken: Token);

        var (editor, _, handler) = Create("""{"success":true}""");
        await editor.UpdateAsync("1", ten with { Category = TemplateCategory.Unknown }, Token);
        Assert.Single(handler.Requests);
    }

    public static TheoryData<string, Func<TemplateComponent>> RefusedValues => new()
    {
        { "up to 10 cards", () => TemplateComponent.Carousel() },
        { "up to 10 cards", () => TemplateComponent.Carousel([.. Enumerable.Repeat(new TemplateCardValues(), 11)]) },
        { "only a header", () => TemplateComponent.Carousel(
            new TemplateCardValues(TemplateComponent.Carousel(new TemplateCardValues()))) },
        { "at most 10 sections", () => TemplateComponent.ProductListButton(0, "sku", Sections(11)) },
        { "title of section 1", () => TemplateComponent.ProductListButton(
            0, "sku", [.. Sections(2).Select(s => s with { Title = null })]) },
        { "products", () => TemplateComponent.ProductListButton(0, "sku", []) },
        { "empty", () => TemplateComponent.ProductListButton(0, " ", Sections(1)) },
        { "empty", () => TemplateComponent.CatalogButton(0, " ") },
        { "empty", () => TemplateComponent.Header(TemplateParameter.FromProduct("1", " ")) },
        { "empty", () => TemplateComponent.Header(TemplateParameter.FromProduct("", "sku")) },
    };

    [Theory]
    [MemberData(nameof(RefusedValues), DisableDiscoveryEnumeration = true)]
    public async Task Values_Meta_refuses_are_not_sent(string reason, Func<TemplateComponent> component)
    {
        var (_, messages, handler) = Create(Sent);

        var exception = await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            messages.SendTemplateAsync("16505551234", Values(component()), cancellationToken: Token));

        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Ten_cards_and_ten_sections_are_sent()
    {
        var (_, messages, handler) = Create(Sent);

        await messages.SendTemplateAsync(
            "16505551234",
            Values(
                TemplateComponent.Carousel([.. Enumerable.Repeat(ProductValues("sku"), 10)]),
                TemplateComponent.ProductListButton(0, "sku", Sections(10))),
            cancellationToken: Token);

        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(1, TemplateProblem.Missing)]
    [InlineData(3, TemplateProblem.Unexpected)]
    public void A_media_carousel_takes_exactly_its_own_cards(int count, TemplateProblem problem)
    {
        var values = new TemplateCardValues(TemplateComponent.Header(Photo()), TemplateComponent.UrlButton(1, "x"));

        var issue = Assert.Single(Carousel(Card(), Card()).Validate(
            Values(TemplateComponent.Carousel([.. Enumerable.Repeat(values, count)]))));

        Assert.Equal(TemplateComponentType.Carousel, issue.Component);
        Assert.Equal(problem, issue.Problem);
        Assert.Null(issue.Card);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void A_product_carousel_of_two_takes_up_to_ten(int count, bool fits)
    {
        var values = Values(
            TemplateComponent.Body(TemplateParameter.FromText("Pablo")),
            TemplateComponent.Carousel([.. Enumerable.Repeat(ProductValues("sku"), count)]));

        Assert.Equal(fits, Example(ProductCards).Template.Validate(values).Count == 0);
    }

    [Fact]
    public void A_problem_in_a_card_names_the_card()
    {
        var good = new TemplateCardValues(TemplateComponent.Header(Photo()), TemplateComponent.UrlButton(1, "x"));

        var issues = Carousel(Card(), Card()).Validate(Values(TemplateComponent.Carousel(
            good,
            new TemplateCardValues(TemplateComponent.Header(TemplateParameter.FromText("not a photo"))))));

        Assert.Equal([TemplateProblem.WrongKind, TemplateProblem.Missing], issues.Select(i => i.Problem));
        Assert.All(issues, issue =>
        {
            Assert.Equal(1, issue.Card);
            Assert.StartsWith("Card 1: ", issue.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void A_missing_or_undeclared_part_is_reported()
    {
        var offer = Example(Offer);
        var withoutExpiry = offer.Values with
        {
            Components = [.. offer.Values.Components.Where(c => c.Type != TemplateComponentType.LimitedTimeOffer)],
        };

        Assert.Equal(
            TemplateComponentType.LimitedTimeOffer,
            Assert.Single(offer.Template.Validate(withoutExpiry)).Component);
        // Without a timer there is nothing to count down to.
        Assert.Empty((offer.Template with
        {
            LimitedTimeOffer = new TemplateLimitedTimeOffer { Text = "Expiring offer!" },
        }).Validate(withoutExpiry));

        var plain = Marketing();
        Assert.Equal(
            [TemplateProblem.Unexpected, TemplateProblem.Unexpected],
            plain.Validate(Values(
                TemplateComponent.LimitedTimeOffer(DateTimeOffset.UnixEpoch),
                TemplateComponent.Carousel(ProductValues("sku")))).Select(i => i.Problem));

        Assert.Equal(TemplateProblem.Missing, Assert.Single(Carousel(Card(), Card()).Validate(Values())).Problem);
        Assert.Equal(
            TemplateProblem.Missing,
            Assert.Single((plain with { Buttons = [TemplateButton.ProductList()] }).Validate(Values())).Problem);
    }

    public static TheoryData<TemplateProblem, ProductSection[]> BadLists => new()
    {
        { TemplateProblem.Missing, [] },
        { TemplateProblem.Missing, [.. Sections(1), new ProductSection { Title = "B", ProductIds = [] }] },
        { TemplateProblem.Missing, [.. Sections(2).Select(s => s with { Title = " " })] },
        { TemplateProblem.Missing, [new ProductSection { ProductIds = [" "] }] },
        { TemplateProblem.Unexpected, Sections(11) },
        { TemplateProblem.Unexpected, [new ProductSection { ProductIds = [.. Enumerable.Repeat("sku", 31)] }] },
        { TemplateProblem.Unexpected, [new ProductSection { Title = new string('x', 25), ProductIds = ["sku"] }] },
    };

    [Theory]
    [MemberData(nameof(BadLists), DisableDiscoveryEnumeration = true)]
    public async Task A_product_list_that_would_not_be_sent_is_reported_beforehand(
        TemplateProblem problem,
        ProductSection[] sections)
    {
        var template = Marketing() with { Buttons = [TemplateButton.ProductList()] };
        var values = Values(TemplateComponent.ProductListButton(0, "sku", sections));

        Assert.Equal(problem, Assert.Single(template.Validate(values)).Problem);

        // And the two agree: what is reported is what a send refuses.
        var (_, messages, handler) = Create(Sent);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            messages.SendTemplateAsync("16505551234", values, cancellationToken: Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Buttons_that_send_an_action_are_told_apart()
    {
        // All three go out as a parameter of type "action", so the type alone says nothing.
        var flow = TemplateComponent.FlowButton(0, "token");
        var catalog = TemplateComponent.CatalogButton(0, "sku");
        var list = TemplateComponent.ProductListButton(0, "sku", Sections(1));

        AssertWrongKind(TemplateButton.Catalog(), flow with { SubType = "CATALOG" });
        AssertWrongKind(TemplateButton.Catalog(), list with { SubType = "CATALOG" });
        AssertWrongKind(TemplateButton.ProductList(), catalog with { SubType = "mpm" });
        AssertWrongKind(TemplateButton.FlowById("Book", "1", "S"), catalog with { SubType = "flow" });

        static void AssertWrongKind(TemplateButton button, TemplateComponent component) => Assert.Equal(
            TemplateProblem.WrongKind,
            Assert.Single((Marketing() with { Buttons = [button] }).Validate(Values(component))).Problem);
    }

    /// <summary>A template of the kind, its JSON, the values for one message and theirs.</summary>
    private static (Template Template, string Components, TemplateMessage Values, string Sent) Example(string kind) =>
        kind switch
        {
            Offer => (
                Marketing("Use {{1}}", "CARIBE25") with
                {
                    Header = TemplateHeader.FromImage("4::aW"),
                    LimitedTimeOffer = new TemplateLimitedTimeOffer { Text = "Expiring offer!", HasExpiration = true },
                    Buttons =
                    [
                        TemplateButton.CopyCode("CARIBE25"),
                        TemplateButton.Link("Book now!", "https://shop.example/offers?code={{1}}", "n3mtql"),
                    ],
                },
                """
                [{"type":"HEADER","format":"IMAGE","example":{"header_handle":["4::aW"]}},
                 {"type":"LIMITED_TIME_OFFER","limited_time_offer":{"text":"Expiring offer!","has_expiration":true}},
                 {"type":"BODY","text":"Use {{1}}","example":{"body_text":[["CARIBE25"]]}},
                 {"type":"BUTTONS","buttons":[
                   {"type":"COPY_CODE","example":"CARIBE25"},
                   {"type":"URL","text":"Book now!","url":"https://shop.example/offers?code={{1}}","example":["n3mtql"]}]}]
                """,
                Values(
                    TemplateComponent.Header(Photo()),
                    TemplateComponent.Body(TemplateParameter.FromText("CARIBE25")),
                    TemplateComponent.LimitedTimeOffer(DateTimeOffset.FromUnixTimeMilliseconds(1698562800000)),
                    TemplateComponent.CopyCodeButton(0, "CARIBE25"),
                    TemplateComponent.UrlButton(1, "n3mtql")),
                """
                [{"type":"header","parameters":[{"type":"image","image":{"id":"42"}}]},
                 {"type":"body","parameters":[{"type":"text","text":"CARIBE25"}]},
                 {"type":"limited_time_offer","parameters":[
                   {"type":"limited_time_offer","limited_time_offer":{"expiration_time_ms":1698562800000}}]},
                 {"type":"button","sub_type":"copy_code","index":"0","parameters":[
                   {"type":"coupon_code","coupon_code":"CARIBE25"}]},
                 {"type":"button","sub_type":"url","index":"1","parameters":[{"type":"text","text":"n3mtql"}]}]
                """),

            MediaCards => (
                Carousel(CardWithBody("BLUE_ELF"), CardWithBody("BUDDHA")),
                """
                [{"type":"BODY","text":"Rare succulents"},
                 {"type":"CAROUSEL","cards":[
                   {"components":[
                     {"type":"HEADER","format":"IMAGE","example":{"header_handle":["4::an"]}},
                     {"type":"BODY","text":"For {{1}}","example":{"body_text":[["Pablo"]]}},
                     {"type":"BUTTONS","buttons":[
                       {"type":"QUICK_REPLY","text":"More like this"},
                       {"type":"URL","text":"Shop","url":"https://shop.example/{{1}}","example":["BLUE_ELF"]}]}]},
                   {"components":[
                     {"type":"HEADER","format":"IMAGE","example":{"header_handle":["4::an"]}},
                     {"type":"BODY","text":"For {{1}}","example":{"body_text":[["Pablo"]]}},
                     {"type":"BUTTONS","buttons":[
                       {"type":"QUICK_REPLY","text":"More like this"},
                       {"type":"URL","text":"Shop","url":"https://shop.example/{{1}}","example":["BUDDHA"]}]}]}]}]
                """,
                Values(TemplateComponent.Carousel(MediaValues("blue-elf"), MediaValues("buddha"))),
                """
                [{"type":"carousel","cards":[
                   {"card_index":0,"components":[
                     {"type":"header","parameters":[{"type":"image","image":{"id":"42"}}]},
                     {"type":"body","parameters":[{"type":"text","text":"Pablo"}]},
                     {"type":"button","sub_type":"quick_reply","index":"0","parameters":[
                       {"type":"payload","payload":"more-blue-elf"}]},
                     {"type":"button","sub_type":"url","index":"1","parameters":[{"type":"text","text":"blue-elf"}]}]},
                   {"card_index":1,"components":[
                     {"type":"header","parameters":[{"type":"image","image":{"id":"42"}}]},
                     {"type":"body","parameters":[{"type":"text","text":"Pablo"}]},
                     {"type":"button","sub_type":"quick_reply","index":"0","parameters":[
                       {"type":"payload","payload":"more-buddha"}]},
                     {"type":"button","sub_type":"url","index":"1","parameters":[{"type":"text","text":"buddha"}]}]}]}]
                """),

            ProductCards => (
                Marketing("For {{1}}", "Pablo") with { Cards = [ProductCard(), ProductCard()] },
                """
                [{"type":"BODY","text":"For {{1}}","example":{"body_text":[["Pablo"]]}},
                 {"type":"CAROUSEL","cards":[
                   {"components":[{"type":"HEADER","format":"PRODUCT"},
                                  {"type":"BUTTONS","buttons":[{"type":"SPM","text":"View"}]}]},
                   {"components":[{"type":"HEADER","format":"PRODUCT"},
                                  {"type":"BUTTONS","buttons":[{"type":"SPM","text":"View"}]}]}]}]
                """,
                Values(
                    TemplateComponent.Body(TemplateParameter.FromText("Pablo")),
                    TemplateComponent.Carousel(ProductValues("a"), ProductValues("b"), ProductValues("c"))),
                """
                [{"type":"body","parameters":[{"type":"text","text":"Pablo"}]},
                 {"type":"carousel","cards":[
                   {"card_index":0,"components":[{"type":"header","parameters":[
                     {"type":"product","product":{"product_retailer_id":"a","catalog_id":"194"}}]}]},
                   {"card_index":1,"components":[{"type":"header","parameters":[
                     {"type":"product","product":{"product_retailer_id":"b","catalog_id":"194"}}]}]},
                   {"card_index":2,"components":[{"type":"header","parameters":[
                     {"type":"product","product":{"product_retailer_id":"c","catalog_id":"194"}}]}]}]}]
                """),

            OneProduct => (
                Marketing() with
                {
                    Header = TemplateHeader.FromProduct(),
                    Footer = "Ends soon",
                    Buttons = [TemplateButton.Product()],
                },
                """
                [{"type":"HEADER","format":"PRODUCT"},{"type":"BODY","text":"Rare succulents"},
                 {"type":"FOOTER","text":"Ends soon"},
                 {"type":"BUTTONS","buttons":[{"type":"SPM","text":"View"}]}]
                """,
                Values(TemplateComponent.Header(TemplateParameter.FromProduct("194", "nqryix03ez"))),
                """
                [{"type":"header","parameters":[
                   {"type":"product","product":{"product_retailer_id":"nqryix03ez","catalog_id":"194"}}]}]
                """),

            ProductList => (
                Marketing() with
                {
                    Header = TemplateHeader.FromText("Forget something?"),
                    Buttons = [TemplateButton.ProductList()],
                },
                """
                [{"type":"HEADER","format":"TEXT","text":"Forget something?"},{"type":"BODY","text":"Rare succulents"},
                 {"type":"BUTTONS","buttons":[{"type":"MPM","text":"View items"}]}]
                """,
                Values(TemplateComponent.ProductListButton(
                    0,
                    "2lc20305pt",
                    [
                        new ProductSection { Title = "Popular Bundles", ProductIds = ["2lc20305pt", "nseiw1x3ch"] },
                        new ProductSection { Title = "Premium", ProductIds = ["n6k6x0y7oe"] },
                    ])),
                """
                [{"type":"button","sub_type":"mpm","index":"0","parameters":[{"type":"action","action":{
                   "thumbnail_product_retailer_id":"2lc20305pt","sections":[
                     {"title":"Popular Bundles","product_items":[
                       {"product_retailer_id":"2lc20305pt"},{"product_retailer_id":"nseiw1x3ch"}]},
                     {"title":"Premium","product_items":[{"product_retailer_id":"n6k6x0y7oe"}]}]}}]}]
                """),

            _ => (
                Marketing() with { Footer = "Best deals", Buttons = [TemplateButton.Catalog()] },
                """
                [{"type":"BODY","text":"Rare succulents"},{"type":"FOOTER","text":"Best deals"},
                 {"type":"BUTTONS","buttons":[{"type":"CATALOG","text":"View catalog"}]}]
                """,
                Values(TemplateComponent.CatalogButton(0, "2lc20305pt")),
                """
                [{"type":"button","sub_type":"CATALOG","index":"0","parameters":[
                   {"type":"action","action":{"thumbnail_product_retailer_id":"2lc20305pt"}}]}]
                """),
        };

    private static Template Marketing(string body = "Rare succulents", string? example = null) => new()
    {
        Name = "promo",
        Language = "en_US",
        Category = TemplateCategory.Marketing,
        Body = new TemplateBody
        {
            Text = body,
            Examples = example is null ? [] : [new TemplateParameterExample(example)],
        },
    };

    private static Template Carousel(params TemplateCard[] cards) => Marketing() with { Cards = cards };

    private static TemplateCard Card(string example = "BLUE_ELF") => new()
    {
        Header = TemplateHeader.FromImage("4::an"),
        Buttons =
        [
            TemplateButton.QuickReply("More like this"),
            TemplateButton.Link("Shop", "https://shop.example/{{1}}", example),
        ],
    };

    private static TemplateCard CardWithBody(string example) => Card(example) with
    {
        Body = new TemplateBody { Text = "For {{1}}", Examples = [new TemplateParameterExample("Pablo")] },
    };

    private static TemplateCard ProductCard() => new()
    {
        Header = TemplateHeader.FromProduct(),
        Buttons = [TemplateButton.Product()],
    };

    private static TemplateParameter Photo() => TemplateParameter.FromImage(MediaSource.FromId("42"));

    private static TemplateCardValues MediaValues(string slug) => new(
        TemplateComponent.Header(Photo()),
        TemplateComponent.Body(TemplateParameter.FromText("Pablo")),
        TemplateComponent.QuickReplyButton(0, $"more-{slug}"),
        TemplateComponent.UrlButton(1, slug));

    private static TemplateCardValues ProductValues(string sku) =>
        new(TemplateComponent.Header(TemplateParameter.FromProduct("194", sku)));

    private static ProductSection[] Sections(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new ProductSection { Title = $"S{i}", ProductIds = [$"sku-{i}"] })];

    private static TemplateMessage Values(params TemplateComponent[] components) =>
        new() { Name = "promo", Language = "en_US", Components = components };

    private const string Sent = """{"messaging_product":"whatsapp","messages":[{"id":"wamid.HBgL"}]}""";

    private static async Task<Template> Read(string components)
    {
        var (templates, _, _) = Create(
            $$"""{"data":[{"name":"n","language":"en","category":"MARKETING","id":"1","components":{{components}}}]}""");

        await foreach (var template in templates.ListAsync(cancellationToken: Token))
        {
            return template;
        }

        throw new InvalidOperationException("Nothing was read.");
    }

    private static async Task AssertUpdateRefused(Template template)
    {
        var (editor, _, handler) = Create("""{"success":true}""");
        await Assert.ThrowsAsync<ArgumentException>(() => editor.UpdateAsync("1", template, Token));
        Assert.Empty(handler.Requests);
    }

    private static void AssertJson(string expected, JsonElement actual) => Assert.True(
        JsonElement.DeepEquals(JsonDocument.Parse(expected).RootElement, actual),
        $"Sent instead: {actual}");

    private static JsonElement Body(StubHttpMessageHandler handler) =>
        JsonDocument.Parse(Assert.Single(handler.Bodies)!).RootElement;

    private static (ITemplatesApi Templates, IMessagesApi Messages, StubHttpMessageHandler Handler) Create(string response)
    {
        var time = new FakeTimeProvider();
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, response);
        var client = new GraphApiClient(
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            new StubCredentialsProvider(new WhatsAppCredentials
            {
                AccessToken = "token-abc",
                PhoneNumberId = "106540352242922",
                WhatsAppBusinessAccountId = "102290129340398",
            }),
            new InMemoryRateLimiter(time),
            new StaticOptionsMonitor<WhatsAppOptions>(new WhatsAppOptions()),
            time);

        return (new TemplatesApi(client, WhatsAppTenant.Default), new MessagesApi(client, WhatsAppTenant.Default), handler);
    }
}
