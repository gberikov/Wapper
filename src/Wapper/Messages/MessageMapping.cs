using System.Globalization;
using System.Text.Json;
using Wapper.Internal;
using Wapper.Media;

namespace Wapper.Messages;

/// <summary>Turns the public message models into the shapes the Cloud API expects.</summary>
internal static class MessageMapping
{
    // What Meta accepts in an interactive message. Checked here because the alternative is
    // its answer to an oversized field: a bare 100 that does not say which field it objected
    // to, on a send that looked perfectly reasonable.
    //
    // The two body limits really do differ — a reply-button message takes 1024 characters and
    // a list message 4096 — and both are Meta's own documented numbers.

    private const int MaxButtons = 3;
    private const int MaxButtonIdLength = 256;
    private const int MaxButtonTitleLength = 20;

    /// <summary>Every interactive body but the list message's, which alone takes 4096.</summary>
    internal const int MaxInteractiveBodyLength = 1024;

    private const int MaxSections = 10;
    private const int MaxRows = 10;
    private const int MaxSectionTitleLength = 24;
    private const int MaxRowIdLength = 200;
    private const int MaxRowTitleLength = 24;
    private const int MaxRowDescriptionLength = 72;
    private const int MaxListButtonLength = 20;
    private const int MaxListBodyLength = 4096;

    private const int MaxHeaderLength = 60;
    private const int MaxFooterLength = 60;

    private const int MaxProducts = 30;
    private const int MinCards = 2;
    private const int MaxCards = 10;
    private const int MaxCardBodyLength = 160;
    private const int MaxCardLineBreaks = 2;

    /// <summary>
    /// The parameter each of these limits is thrown against: the message the caller handed in.
    /// </summary>
    private const string MessageParameter = "message";

    public static MediaPayload ToPayload(this MediaSource source, string? caption = null, string? fileName = null)
    {
        if (source.Id is null && source.Link is null)
        {
            throw new ArgumentException(
                "The media source names neither an uploaded id nor a link.",
                nameof(source));
        }

        return new MediaPayload
        {
            Id = source.Id,
            Link = source.Link?.AbsoluteUri,
            Caption = caption,
            FileName = fileName,
        };
    }

    public static LocationPayload ToPayload(this Location location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return new LocationPayload
        {
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            Name = location.Name,
            // Sent whether or not there is a name. WhatsApp only shows the address under one,
            // but that is a display rule for WhatsApp to apply — dropping the field here
            // would lose it from a location merely being forwarded on.
            Address = location.Address,
        };
    }

    public static ContactPayload ToPayload(this Contact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);

        return new ContactPayload
        {
            Name = new ContactNamePayload
            {
                FormattedName = contact.Name.FormattedName,
                FirstName = contact.Name.FirstName,
                LastName = contact.Name.LastName,
                MiddleName = contact.Name.MiddleName,
                Prefix = contact.Name.Prefix,
                Suffix = contact.Name.Suffix,
            },
            Phones = Map(contact.Phones, p => new ContactPhonePayload
            {
                Phone = p.Phone,
                Type = p.Type,
                WaId = p.WhatsAppId,
            }),
            Emails = Map(contact.Emails, e => new ContactEmailPayload { Email = e.Email, Type = e.Type }),
            Urls = Map(contact.Urls, u => new ContactUrlPayload { Url = u.Url, Type = u.Type }),
            Addresses = Map(contact.Addresses, a => new ContactAddressPayload
            {
                Street = a.Street,
                City = a.City,
                State = a.State,
                Zip = a.Zip,
                Country = a.Country,
                CountryCode = a.CountryCode,
                Type = a.Type,
            }),
            Org = contact.Organisation is { } org
                ? new ContactOrgPayload
                {
                    Company = org.Company,
                    Department = org.Department,
                    Title = org.Title,
                }
                : null,
            // The raw form survives a round trip: a card received with a partial birthday
            // forwards with it rather than losing it.
            Birthday = contact.Birthday?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? contact.RawBirthday,
        };
    }

    public static InteractivePayload ToPayload(this ButtonMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Buttons.Count is 0 or > MaxButtons)
        {
            throw new ArgumentException(
                $"A reply-button message carries one to {MaxButtons} buttons, and this one has " +
                $"{message.Buttons.Count}. Use a list message for more choices.",
                nameof(message));
        }

        Limit(message.Body, MaxInteractiveBodyLength, "The body of a reply-button message");
        Limit(message.Header?.Text, MaxHeaderLength, "A text header");
        Limit(message.Footer, MaxFooterLength, "A footer");

        for (var i = 0; i < message.Buttons.Count; i++)
        {
            Limit(message.Buttons[i].Id, MaxButtonIdLength, $"The id of button {i + 1}");
            Limit(message.Buttons[i].Title, MaxButtonTitleLength, $"The title of button {i + 1}");
        }

        return new InteractivePayload
        {
            Type = "button",
            Header = message.Header?.ToPayload(),
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                Buttons = [.. message.Buttons.Select(b => new InteractiveButtonPayload
                {
                    Reply = new InteractiveReplyPayload { Id = b.Id, Title = b.Title },
                })],
            },
        };
    }

    public static InteractivePayload ToPayload(this ListMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var rows = message.Sections.Sum(s => s.Rows.Count);
        if (rows is 0 or > MaxRows)
        {
            throw new ArgumentException(
                $"A list message carries one to {MaxRows} rows across all its sections, and this " +
                $"one has {rows}.",
                nameof(message));
        }

        if (message.Sections.Count > MaxSections)
        {
            throw new ArgumentException(
                $"A list message carries at most {MaxSections} sections, and this one has " +
                $"{message.Sections.Count}.",
                nameof(message));
        }

        Limit(message.Body, MaxListBodyLength, "The body of a list message");
        Limit(message.Header, MaxHeaderLength, "A text header");
        Limit(message.Footer, MaxFooterLength, "A footer");
        Limit(message.ButtonText, MaxListButtonLength, "The text on the button that opens a list");

        for (var s = 0; s < message.Sections.Count; s++)
        {
            var section = message.Sections[s];

            Limit(section.Title, MaxSectionTitleLength, $"The title of section {s + 1}");

            for (var r = 0; r < section.Rows.Count; r++)
            {
                // Numbered within the section, because that is how the caller wrote them.
                var where = $"row {r + 1} of section {s + 1}";

                Limit(section.Rows[r].Id, MaxRowIdLength, $"The id of {where}");
                Limit(section.Rows[r].Title, MaxRowTitleLength, $"The title of {where}");
                Limit(section.Rows[r].Description, MaxRowDescriptionLength, $"The description of {where}");
            }
        }

        return new InteractivePayload
        {
            Type = "list",
            // A list message only accepts a text header, whatever the other interactive
            // types allow.
            Header = message.Header is null
                ? null
                : new InteractiveHeaderPayload { Type = "text", Text = message.Header },
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                Button = message.ButtonText,
                Sections = [.. message.Sections.Select(s => new InteractiveSectionPayload
                {
                    Title = s.Title,
                    Rows = [.. s.Rows.Select(r => new InteractiveRowPayload
                    {
                        Id = r.Id,
                        Title = r.Title,
                        Description = r.Description,
                    })],
                })],
            },
        };
    }

    public static InteractivePayload ToPayload(this CallToActionMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // The same documented limits as the other interactive types, and the same bare 100
        // from Meta when one is passed.
        Limit(message.Body, MaxInteractiveBodyLength, "The body of a call-to-action message");
        Limit(message.Header?.Text, MaxHeaderLength, "A text header");
        Limit(message.Footer, MaxFooterLength, "A footer");
        Limit(message.ButtonText, MaxButtonTitleLength, "The label on a call-to-action button");

        return new InteractivePayload
        {
            Type = "cta_url",
            Header = message.Header?.ToPayload(),
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                Name = "cta_url",
                Parameters = new InteractiveParametersPayload
                {
                    DisplayText = message.ButtonText,
                    Url = Link(message.Url, "The link of a call-to-action button"),
                },
            },
        };
    }

    public static InteractivePayload ToPayload(this FlowMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(message.FlowToken);

        // The button label is not limited here: Meta only advises 30 characters for the
        // flow_cta rather than documenting a hard cap.
        Limit(message.Body, MaxInteractiveBodyLength, "The body of a Flow message");
        Limit(message.Header?.Text, MaxHeaderLength, "A text header");
        Limit(message.Footer, MaxFooterLength, "A footer");

        if (string.IsNullOrWhiteSpace(message.FlowId) == string.IsNullOrWhiteSpace(message.FlowName))
        {
            throw new ArgumentException(
                "A Flow message names the Flow either by id or by name, and this one names " +
                (string.IsNullOrWhiteSpace(message.FlowId) ? "neither." : "both."),
                nameof(message));
        }

        if (message.Action == FlowAction.Navigate && string.IsNullOrWhiteSpace(message.Screen))
        {
            // Meta answers this with a bare 100 that does not mention the screen.
            throw new ArgumentException(
                "A Flow that navigates opens on a screen, so Screen has to be set. Use " +
                $"{nameof(FlowAction)}.{nameof(FlowAction.DataExchange)} to let the Flow's " +
                "endpoint decide instead.",
                nameof(message));
        }

        if (message.Action == FlowAction.DataExchange
            && (message.Screen is not null || message.DataJson is not null))
        {
            // The first screen comes from the endpoint, so there is nothing to name and
            // nothing to hand it. Meta rejects the payload outright rather than ignoring it.
            throw new ArgumentException(
                "A Flow that asks its endpoint for the first screen takes neither a Screen " +
                "nor DataJson. Leave both unset, or use " +
                $"{nameof(FlowAction)}.{nameof(FlowAction.Navigate)} to open on a screen of " +
                "your own.",
                nameof(message));
        }

        return new InteractivePayload
        {
            Type = "flow",
            Header = message.Header?.ToPayload(),
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                Name = "flow",
                Parameters = new InteractiveParametersPayload
                {
                    FlowMessageVersion = "3",
                    FlowToken = message.FlowToken,
                    FlowId = message.FlowId,
                    FlowName = message.FlowName,
                    FlowCallToAction = message.ButtonText,
                    FlowAction = message.Action == FlowAction.DataExchange
                        ? "data_exchange"
                        : "navigate",
                    Mode = message.Draft ? "draft" : null,
                    FlowActionPayload = message.Screen is null && message.DataJson is null
                        ? null
                        : new FlowActionPayload
                        {
                            Screen = message.Screen,
                            Data = ParseData(message.DataJson, nameof(FlowMessage.DataJson)),
                        },
                },
            },
        };
    }

    public static InteractivePayload ToPayload(this ProductMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Meta documents no limit for the body of a product or a product list, so none is
        // checked: a wrong guess would refuse a message Meta accepts.
        Required(message.CatalogId, "The catalog id");
        Required(message.ProductId, "The product id");
        Limit(message.Footer, MaxFooterLength, "A footer");

        return new InteractivePayload
        {
            Type = "product",
            Body = message.Body is null ? null : new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = ProductAction(message.CatalogId, message.ProductId),
        };
    }

    public static InteractivePayload ToPayload(this ProductListMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        Required(message.CatalogId, "The catalog id");
        Required(message.Header, "The header of a product list");
        Required(message.Body, "The body of a product list");
        Limit(message.Header, MaxHeaderLength, "A text header");
        Limit(message.Footer, MaxFooterLength, "A footer");

        return new InteractivePayload
        {
            Type = "product_list",
            Header = new InteractiveHeaderPayload { Type = "text", Text = message.Header },
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                CatalogId = message.CatalogId,
                Sections = ProductSections(message.Sections),
            },
        };
    }

    /// <summary>The products of a list, whether in a message or behind a template's button.</summary>
    private static List<InteractiveSectionPayload> ProductSections(IReadOnlyList<ProductSection> sections)
    {
        var products = sections.Sum(s => s.ProductIds.Count);
        if (products is 0 or > MaxProducts)
        {
            throw new ArgumentException(
                $"A product list carries one to {MaxProducts} products across all its sections, " +
                $"and this one has {products}.",
                MessageParameter);
        }

        for (var s = 0; s < sections.Count; s++)
        {
            var section = sections[s];

            if (section.ProductIds.Count == 0)
            {
                throw new ArgumentException($"Section {s + 1} has no products.", MessageParameter);
            }

            if (sections.Count > 1)
            {
                Required(section.Title, $"With more than one section, the title of section {s + 1}");
            }

            Limit(section.Title, MaxSectionTitleLength, $"The title of section {s + 1}");

            for (var p = 0; p < section.ProductIds.Count; p++)
            {
                Required(section.ProductIds[p], $"The id of product {p + 1} of section {s + 1}");
            }
        }

        return [.. sections.Select(s => new InteractiveSectionPayload
        {
            Title = s.Title,
            ProductItems = [.. s.ProductIds.Select(id => new InteractiveProductPayload
            {
                ProductRetailerId = id,
            })],
        })];
    }

    public static InteractivePayload ToPayload(this CatalogMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        Required(message.Body, "The body of a catalog message");
        Limit(message.Body, MaxInteractiveBodyLength, "The body of a catalog message");
        Limit(message.Footer, MaxFooterLength, "A footer");

        if (message.ThumbnailProductId is not null)
        {
            Required(message.ThumbnailProductId, "The thumbnail's product id");
        }

        return new InteractivePayload
        {
            Type = "catalog_message",
            Body = new InteractiveTextPayload { Text = message.Body },
            Footer = Footer(message.Footer),
            Action = new InteractiveActionPayload
            {
                Name = "catalog_message",
                Parameters = message.ThumbnailProductId is null
                    ? null
                    : new InteractiveParametersPayload
                    {
                        ThumbnailProductRetailerId = message.ThumbnailProductId,
                    },
            },
        };
    }

    public static InteractivePayload ToPayload(this ProductCarouselMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        Required(message.CatalogId, "The catalog id");

        for (var i = 0; i < message.ProductIds.Count; i++)
        {
            Required(message.ProductIds[i], $"The id of product {i + 1}");
        }

        return Carousel(message.Body, [.. message.ProductIds.Select((id, i) => new InteractiveCardPayload
        {
            CardIndex = i,
            Type = "product",
            Action = ProductAction(message.CatalogId, id),
        })]);
    }

    public static InteractivePayload ToPayload(this CarouselMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        for (var i = 0; i < message.Cards.Count; i++)
        {
            Check(message.Cards[i], $"card {i + 1}");

            // No buttons is a link, so this compares the kind as well as the number.
            if ((message.Cards[i].Buttons?.Count ?? 0) != (message.Cards[0].Buttons?.Count ?? 0))
            {
                throw new ArgumentException(
                    "The cards of a carousel all have the same kind of button and the same number " +
                    $"of them, and card {i + 1} differs from the first.",
                    nameof(message));
            }
        }

        return Carousel(message.Body, [.. message.Cards.Select((card, i) => new InteractiveCardPayload
        {
            CardIndex = i,
            // With quick replies too: that is how Meta's own example of them reads.
            Type = "cta_url",
            Header = card.Header.ToPayload(),
            Body = card.Body is null ? null : new InteractiveTextPayload { Text = card.Body },
            Action = card.Url is null
                ? new InteractiveActionPayload
                {
                    Buttons = [.. card.Buttons!.Select(b => new InteractiveButtonPayload
                    {
                        Type = "quick_reply",
                        QuickReply = new InteractiveReplyPayload { Id = b.Id, Title = b.Title },
                    })],
                }
                : new InteractiveActionPayload
                {
                    Name = "cta_url",
                    Parameters = new InteractiveParametersPayload
                    {
                        DisplayText = card.ButtonText,
                        Url = Link(card.Url, $"The link of card {i + 1}"),
                    },
                },
        })]);
    }

    private static void Check(CarouselCard card, string where)
    {
        if (card.Header.Type is not ("image" or "video"))
        {
            throw new ArgumentException(
                $"The header of {where} is an image or a video, and this one is '{card.Header.Type}'.",
                MessageParameter);
        }

        var hasLink = card.Url is not null && !string.IsNullOrWhiteSpace(card.ButtonText);
        var hasPartOfLink = card.Url is not null || card.ButtonText is not null;
        var hasReplies = card.Buttons is { Count: > 0 };

        if (hasReplies ? hasPartOfLink : !hasLink)
        {
            throw new ArgumentException(
                $"{nameof(CarouselCard.Url)} with {nameof(CarouselCard.ButtonText)}, or " +
                $"{nameof(CarouselCard.Buttons)}: {where} needs one of the two and not both.",
                MessageParameter);
        }

        Limit(card.Body, MaxCardBodyLength, $"The body of {where}");
        Limit(card.ButtonText, MaxButtonTitleLength, $"The label on the button of {where}");

        if (card.Body?.ReplaceLineEndings("\n").Count(c => c == '\n') > MaxCardLineBreaks)
        {
            throw new ArgumentException(
                $"The body of {where} has more than {MaxCardLineBreaks} line breaks.",
                MessageParameter);
        }

        for (var b = 0; b < (card.Buttons?.Count ?? 0); b++)
        {
            var button = card.Buttons![b];

            Required(button.Id, $"The id of button {b + 1} of {where}");
            Limit(button.Id, MaxButtonIdLength, $"The id of button {b + 1} of {where}");
            Required(button.Title, $"The title of button {b + 1} of {where}");
            Limit(button.Title, MaxButtonTitleLength, $"The title of button {b + 1} of {where}");
        }
    }

    private static InteractivePayload Carousel(string body, List<InteractiveCardPayload> cards)
    {
        Required(body, "The body of a carousel");
        Limit(body, MaxInteractiveBodyLength, "The body of a carousel");

        if (cards.Count is < MinCards or > MaxCards)
        {
            throw new ArgumentException(
                $"A carousel carries {MinCards} to {MaxCards} cards, and this one has {cards.Count}.",
                MessageParameter);
        }

        return new InteractivePayload
        {
            Type = "carousel",
            Body = new InteractiveTextPayload { Text = body },
            Action = new InteractiveActionPayload { Cards = cards },
        };
    }

    private static InteractiveActionPayload ProductAction(string catalogId, string productId) => new()
    {
        CatalogId = catalogId,
        ProductRetailerId = productId,
    };

    /// <remarks>
    /// Parsed rather than passed through as a string: the Flow expects an object, and a
    /// string containing JSON is not one. Parsing here also means a malformed document is a
    /// clear argument failure instead of a bare 100 from Meta.
    /// </remarks>
    private static JsonElement? ParseData(string? json, string property)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException(
                    $"The data handed to a Flow screen is a JSON object, and this is a " +
                    $"{document.RootElement.ValueKind}.",
                    property);
            }

            using var properties = document.RootElement.EnumerateObject();

            if (!properties.MoveNext())
            {
                // Meta documents the data as a non-empty object and rejects {} with a bare
                // 100. Leaving the property unset is how a screen is handed nothing.
                throw new ArgumentException(
                    "The data handed to a Flow screen is a non-empty JSON object, and this " +
                    $"one is empty. Leave {property} unset to hand the " +
                    "screen nothing.",
                    property);
            }

            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new ArgumentException(
                "The data handed to a Flow screen is not valid JSON.",
                property,
                exception);
        }
    }

    public static TemplatePayload ToPayload(this TemplateMessage template)
    {
        ArgumentNullException.ThrowIfNull(template);

        return new TemplatePayload
        {
            Name = template.Name,
            Language = new TemplateLanguagePayload { Code = template.Language },
            Components = template.Components.Count == 0
                ? null
                : [.. template.Components.Select(ToPayload)],
        };
    }

    private static InteractiveHeaderPayload ToPayload(this InteractiveHeader header) => header.Type switch
    {
        "text" => new InteractiveHeaderPayload { Type = "text", Text = header.Text },
        "image" => new InteractiveHeaderPayload { Type = "image", Image = header.Media!.Value.ToPayload() },
        "video" => new InteractiveHeaderPayload { Type = "video", Video = header.Media!.Value.ToPayload() },
        "document" => new InteractiveHeaderPayload
        {
            Type = "document",
            Document = header.Media!.Value.ToPayload(fileName: header.FileName),
        },
        _ => throw new ArgumentException($"Unknown interactive header type '{header.Type}'.", nameof(header)),
    };

    private static TemplateComponentPayload ToPayload(TemplateComponent component) => new()
    {
        Type = component.Type switch
        {
            TemplateComponentType.Header => "header",
            TemplateComponentType.Body => "body",
            TemplateComponentType.Button => "button",
            TemplateComponentType.Carousel => "carousel",
            TemplateComponentType.LimitedTimeOffer => "limited_time_offer",
            _ => throw new ArgumentException(
                $"Unknown template component type '{component.Type}'.",
                nameof(component)),
        },
        SubType = component.SubType,
        // Meta takes the button index as a string, not a number.
        Index = component.Index?.ToString(CultureInfo.InvariantCulture),
        Parameters = component.Parameters.Count == 0
            ? null
            : [.. component.Parameters.Select(ToPayload)],
        Cards = component.Type == TemplateComponentType.Carousel ? ToPayload(component.Cards) : null,
    };

    private static List<TemplateCardPayload> ToPayload(IReadOnlyList<TemplateCardValues> cards)
    {
        // One card is let through: how many the template takes is for Validate, which has it.
        if (cards.Count is 0 or > MaxCards)
        {
            throw new ArgumentException(
                $"A carousel template carries up to {MaxCards} cards, and this one has {cards.Count}.",
                MessageParameter);
        }

        if (cards.Any(card => card.Components.Any(component => component.Type is not
            (TemplateComponentType.Header or TemplateComponentType.Body or TemplateComponentType.Button))))
        {
            throw new ArgumentException(
                "A card of a carousel template holds only a header, a body and buttons.",
                MessageParameter);
        }

        return [.. cards.Select((card, index) => new TemplateCardPayload
        {
            CardIndex = index,
            Components = [.. card.Components.Select(ToPayload)],
        })];
    }

    private static List<InteractiveSectionPayload> TemplateSections(IReadOnlyList<ProductSection> sections)
    {
        // Documented for the template only; the product list message gives no such number.
        if (sections.Count > MaxSections)
        {
            throw new ArgumentException(
                $"A product list template carries at most {MaxSections} sections, and this one " +
                $"has {sections.Count}.",
                MessageParameter);
        }

        return ProductSections(sections);
    }

    private static TemplateParameterPayload ToPayload(TemplateParameter parameter) => new()
    {
        Type = parameter.Type,
        ParameterName = parameter.Name,
        Text = parameter.Text,
        Payload = parameter.PayloadValue,
        Image = parameter.Type == "image" ? parameter.Media!.Value.ToPayload() : null,
        Video = parameter.Type == "video" ? parameter.Media!.Value.ToPayload() : null,
        Document = parameter.Type == "document"
            ? parameter.Media!.Value.ToPayload(fileName: parameter.FileName)
            : null,
        CouponCode = parameter.CouponCode,
        Location = parameter.Location is { } point
            ? new TemplateLocationPayload
            {
                // Strings here, unlike the location message, which takes numbers.
                Latitude = point.Latitude.ToString(CultureInfo.InvariantCulture),
                Longitude = point.Longitude.ToString(CultureInfo.InvariantCulture),
                Name = point.Name,
                Address = point.Address,
            }
            : null,
        Currency = parameter.Currency is { } currency
            ? new TemplateCurrencyPayload
            {
                FallbackValue = currency.FallbackValue,
                Code = currency.Code,
                Amount1000 = currency.AmountInThousandths,
            }
            : null,
        DateTime = parameter.DateTimeText is { } moment
            ? new TemplateDateTimePayload { FallbackValue = moment }
            : null,
        Action = parameter.Type == "action"
            ? new TemplateActionPayload
            {
                FlowToken = parameter.FlowToken,
                FlowActionData = ParseData(parameter.FlowDataJson, nameof(TemplateParameter.FlowDataJson)),
                ThumbnailProductRetailerId = parameter.ThumbnailProductId,
                Sections = parameter.Sections is { } sections ? TemplateSections(sections) : null,
            }
            : null,
        Product = parameter.ProductId is null
            ? null
            : new TemplateProductPayload
            {
                ProductRetailerId = parameter.ProductId,
                CatalogId = parameter.CatalogId,
            },
        LimitedTimeOffer = parameter.ExpiresAt is { } expiresAt
            ? new TemplateOfferExpiryPayload { ExpirationTimeMs = expiresAt.ToUnixTimeMilliseconds() }
            : null,
    };

    private static InteractiveTextPayload? Footer(string? footer) =>
        footer is null ? null : new InteractiveTextPayload { Text = footer };

    /// <summary>
    /// Refuses a field longer than Meta accepts, saying which field and how long it is.
    /// </summary>
    /// <remarks>
    /// Naming the field is the whole point. Meta answers an oversized one with a bare
    /// <c>100</c> that says nothing about which of a dozen strings it objected to, and a list
    /// message has one per row.
    /// </remarks>
    internal static void Limit(string? value, int max, string what, string paramName = MessageParameter)
    {
        if (value is not null && value.Length > max)
        {
            throw new ArgumentException(
                $"{what} is at most {max} characters, and this one is {value.Length}.",
                paramName);
        }
    }

    private static string Link(Uri url, string what) => url.IsAbsoluteUri
        ? url.AbsoluteUri
        : throw new ArgumentException($"{what} is an absolute address, and '{url}' is not.", MessageParameter);

    private static void Required(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{what} is required, and this one is empty.", MessageParameter);
        }
    }

    private static List<TTarget>? Map<TSource, TTarget>(
        IReadOnlyList<TSource> source,
        Func<TSource, TTarget> map) =>
        source.Count == 0 ? null : [.. source.Select(map)];
}
