using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Wapper.Internal;
using Wapper.Messages;
using Wapper.Webhooks;

namespace Wapper.Templates;

/// <summary>Between the public template model and the shapes the management API uses.</summary>
internal static class TemplateMapping
{
    private const int MinCards = 2;
    private const int MaxCards = 10;

    public static TemplateDefinitionPayload ToPayload(this Template template, bool? allowCategoryChange)
    {
        ArgumentNullException.ThrowIfNull(template);
        RequireMarketing(template);

        return new TemplateDefinitionPayload
        {
            Name = template.Name,
            Language = template.Language,
            Category = ToWire(template.Category),
            ParameterFormat = template.ParameterFormat == TemplateParameterFormat.Named
                ? "NAMED"
                : "POSITIONAL",
            AllowCategoryChange = allowCategoryChange,
            MessageSendTtlSeconds = template.TimeToLive is { } ttl ? (int)ttl.TotalSeconds : null,
            Components = ToComponents(template),
            DegreesOfFreedomSpec = CreativeFeatures(template),
        };
    }

    /// <summary>The optimizations to send with a template, when it says any.</summary>
    public static System.Text.Json.JsonElement? CreativeFeatures(Template template) =>
        template.CreativeFeatures is { } features
            ? CreativeFeatureMapping.ToSpec(features, nameof(template))
            : null;

    /// <summary>The components alone, which is all an edit is allowed to send.</summary>
    public static List<TemplateComponentDefinitionPayload> ToComponents(Template template)
    {
        ArgumentNullException.ThrowIfNull(template);

        if (template.UnknownComponents.Count > 0)
        {
            // Components are replaced wholesale, not merged. Writing this template back
            // without the components this library cannot model would silently erase them at
            // Meta, all over a typo fix in the body.
            throw new ArgumentException(
                "This template carries components this library has no typed form for " +
                $"({string.Join(", ", template.UnknownComponents)}). An edit replaces the " +
                "components wholesale, so writing it back would erase them at Meta. Edit it " +
                "in WhatsApp Manager, or through Raw.",
                nameof(template));
        }

        CheckOffer(template);
        CheckCards(template);

        var components = new List<TemplateComponentDefinitionPayload>(5);

        if (template.Header is { } header)
        {
            components.Add(ToPayload(header, template.ParameterFormat));
        }

        if (template.LimitedTimeOffer is { } offer)
        {
            components.Add(new TemplateComponentDefinitionPayload
            {
                Type = "LIMITED_TIME_OFFER",
                LimitedTimeOffer = JsonSerializer.SerializeToElement(
                    new TemplateLimitedTimeOfferPayload
                    {
                        Text = offer.Text,
                        HasExpiration = offer.HasExpiration,
                    },
                    TemplatePartsJsonContext.Default.TemplateLimitedTimeOfferPayload),
            });
        }

        components.Add(ToPayload(template.Body, template.ParameterFormat));

        if (HasFooter(template))
        {
            components.Add(new TemplateComponentDefinitionPayload
            {
                Type = "FOOTER",
                // The expiry replaces the footer text rather than joining it: Meta writes
                // that sentence itself so it comes out translated.
                Text = template.CodeExpirationMinutes is null ? template.Footer : null,
                CodeExpirationMinutes = template.CodeExpirationMinutes,
            });
        }

        if (template.Buttons.Count > 0)
        {
            components.Add(ToPayload(template.Buttons));
        }

        if (template.Cards.Count > 0)
        {
            components.Add(new TemplateComponentDefinitionPayload
            {
                Type = "CAROUSEL",
                Cards = JsonSerializer.SerializeToElement(
                    [.. template.Cards.Select(card => ToPayload(card, template.ParameterFormat))],
                    TemplatePartsJsonContext.Default.ListTemplateCardDefinitionPayload),
            });
        }

        return components;
    }

    /// <remarks>
    /// Checked on create only. An edit never sends the category, and may be handed one this
    /// library does not know.
    /// </remarks>
    private static void RequireMarketing(Template template)
    {
        var marketingOnly = template.LimitedTimeOffer is not null
            || template.Cards.Count > 0
            || template.Header?.Format == TemplateHeaderFormat.Product
            || template.Buttons.Any(button => button.Kind
                is TemplateButtonKind.Product
                or TemplateButtonKind.ProductList
                or TemplateButtonKind.Catalog);

        if (marketingOnly && template.Category != TemplateCategory.Marketing)
        {
            throw new ArgumentException(
                "Carousels, limited-time offers and product templates are marketing templates, " +
                $"and this one is filed as {template.Category}.",
                nameof(template));
        }
    }

    /// <summary>Whether a footer goes out: a text of its own, or the expiry Meta writes there.</summary>
    private static bool HasFooter(Template template) =>
        !string.IsNullOrEmpty(template.Footer) || template.CodeExpirationMinutes is not null;

    private static void CheckOffer(Template template)
    {
        if (template.LimitedTimeOffer is null)
        {
            return;
        }

        if (HasFooter(template))
        {
            throw new ArgumentException("A limited-time offer takes no footer.", nameof(template));
        }

        if (template.Header is { Format: not (TemplateHeaderFormat.Image or TemplateHeaderFormat.Video) } header)
        {
            throw new ArgumentException(
                "The header of a limited-time offer is an image or a video, and this one is " +
                $"{header.Format}.",
                nameof(template));
        }
    }

    private static void CheckCards(Template template)
    {
        var cards = template.Cards;

        if (cards.Count == 0)
        {
            return;
        }

        if (cards.Count is < MinCards or > MaxCards)
        {
            throw new ArgumentException(
                $"A carousel has {MinCards} to {MaxCards} cards, and this one has {cards.Count}.",
                nameof(template));
        }

        if (template is not { Header: null, LimitedTimeOffer: null, Buttons.Count: 0 }
            || HasFooter(template))
        {
            throw new ArgumentException(
                "Beside its cards a carousel template has only a body. The header and the " +
                "buttons go on each card.",
                nameof(template));
        }

        var first = cards[0];

        if (first.Header.Format is not
            (TemplateHeaderFormat.Image or TemplateHeaderFormat.Video or TemplateHeaderFormat.Product))
        {
            throw new ArgumentException(
                "The header of a card is an image, a video or a product, and this one is " +
                $"{first.Header.Format}.",
                nameof(template));
        }

        for (var index = 1; index < cards.Count; index++)
        {
            var card = cards[index];

            if (card.Header.Format != first.Header.Format
                || card.Body is null != first.Body is null
                || !card.Buttons.Select(b => b.Kind).SequenceEqual(first.Buttons.Select(b => b.Kind)))
            {
                throw new ArgumentException(
                    "Every card of a carousel has the same kind of header, a body on all or " +
                    $"none, and the same buttons in the same order. Card {index} differs from " +
                    "card 0.",
                    nameof(template));
            }
        }
    }

    private static TemplateCardDefinitionPayload ToPayload(TemplateCard card, TemplateParameterFormat format)
    {
        var components = new List<TemplateComponentDefinitionPayload>(3) { ToPayload(card.Header, format) };

        if (card.Body is { } body)
        {
            components.Add(ToPayload(body, format));
        }

        if (card.Buttons.Count > 0)
        {
            components.Add(ToPayload(card.Buttons));
        }

        return new TemplateCardDefinitionPayload { Components = components };
    }

    private static TemplateComponentDefinitionPayload ToPayload(TemplateBody body, TemplateParameterFormat format) => new()
    {
        Type = "BODY",
        // Left out on an authentication template, which Meta writes itself and refuses to
        // accept text for.
        Text = string.IsNullOrEmpty(body.Text) ? null : body.Text,
        Example = BodyExample(body.Examples, format),
        AddSecurityRecommendation = body.AddSecurityRecommendation,
    };

    private static TemplateComponentDefinitionPayload ToPayload(IReadOnlyList<TemplateButton> buttons) => new()
    {
        Type = "BUTTONS",
        Buttons = [.. buttons.Select(ToPayload)],
    };

    public static Template ToTemplate(this TemplateDefinitionPayload payload)
    {
        var format = string.Equals(payload.ParameterFormat, "NAMED", StringComparison.OrdinalIgnoreCase)
            ? TemplateParameterFormat.Named
            : TemplateParameterFormat.Positional;

        TemplateHeader? header = null;
        TemplateBody? body = null;
        string? footer = null;
        int? codeExpiration = null;
        IReadOnlyList<TemplateButton> buttons = [];
        TemplateLimitedTimeOffer? offer = null;
        IReadOnlyList<TemplateCard> cards = [];
        List<string>? unknown = null;
        List<string>? unknownJson = null;

        foreach (var component in payload.Components ?? [])
        {
            switch (component.Type?.ToUpperInvariant())
            {
                // A header of a format this library does not know falls through to the
                // unknown ones: dropped here, an edit would erase it.
                case "HEADER" when ToHeader(component) is { } known:
                    header = known;
                    break;

                case "BODY":
                    body = ToBody(component);
                    break;

                case "LIMITED_TIME_OFFER" when ToOffer(component) is { } known:
                    offer = known;
                    break;

                case "CAROUSEL" when ToCards(component) is { } known:
                    cards = known;
                    break;

                case "FOOTER":
                    footer = component.Text;
                    codeExpiration = component.CodeExpirationMinutes;
                    break;

                case "BUTTONS":
                    buttons = [.. (component.Buttons ?? []).Select(ToButton)];
                    break;

                default:
                    // Meta adds component types without warning. Failing the whole read over
                    // one would take the listing with it, so the component is recorded by its
                    // type — which is also what stops an edit erasing it unseen — and kept
                    // whole as JSON, for an application that knows what to do with it.
                    (unknown ??= []).Add(component.Type ?? "(untyped)");
                    (unknownJson ??= []).Add(System.Text.Json.JsonSerializer.Serialize(
                        component,
                        WhatsAppJsonContext.Default.TemplateComponentDefinitionPayload));
                    break;
            }
        }

        return new Template
        {
            Id = payload.Id,
            Name = payload.Name ?? string.Empty,
            Language = payload.Language ?? string.Empty,
            Category = ParseCategory(payload.Category),
            RawCategory = payload.Category,
            Status = ParseStatus(payload.Status),
            RawStatus = payload.Status,
            SubCategory = payload.SubCategory,
            ParameterFormat = format,
            Header = header,
            // The body is the one component Meta requires, so its absence means the payload
            // was not a template at all.
            Body = body ?? new TemplateBody { Text = string.Empty },
            Footer = footer,
            CodeExpirationMinutes = codeExpiration,
            Buttons = buttons,
            LimitedTimeOffer = offer,
            Cards = cards,
            TimeToLive = payload.MessageSendTtlSeconds is { } seconds
                ? TimeSpan.FromSeconds(seconds)
                : null,
            QualityScore = ParseQuality(payload.QualityScore?.Score),
            RawQualityScore = payload.QualityScore?.Score,
            RejectedReason = payload.RejectedReason,
            PreviousCategory = ParseCategory(payload.PreviousCategory),
            UnknownComponents = unknown ?? [],
            UnknownComponentsJson = unknownJson ?? [],
            CreativeFeatures = payload.DegreesOfFreedomSpec is { ValueKind: System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array } spec
                ? CreativeFeatureMapping.FromSpec(spec)
                : null,
        };
    }

    private static TemplateBody ToBody(TemplateComponentDefinitionPayload component) => new()
    {
        Text = component.Text ?? string.Empty,
        Examples = ReadBodyExamples(component.Example),
        AddSecurityRecommendation = component.AddSecurityRecommendation,
    };

    /// <summary>
    /// The offer, or null when it holds anything this library cannot write back.
    /// </summary>
    private static TemplateLimitedTimeOffer? ToOffer(TemplateComponentDefinitionPayload component)
    {
        var payload = ReadStrictly(
            component,
            component.LimitedTimeOffer,
            TemplatePartsJsonContext.Default.TemplateLimitedTimeOfferPayload);

        return payload?.Text is { } text
            ? new TemplateLimitedTimeOffer { Text = text, HasExpiration = payload.HasExpiration }
            : null;
    }

    /// <summary>A part of a component, or null when either has a field this library does not know.</summary>
    private static T? ReadStrictly<T>(
        TemplateComponentDefinitionPayload component,
        JsonElement? json,
        JsonTypeInfo<T> type)
        where T : class
    {
        if (component.Extra is { Count: > 0 })
        {
            return null;
        }

        try
        {
            return json?.Deserialize(type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The cards of a carousel, or null when any part of any card is not something this
    /// library can write back.
    /// </summary>
    /// <remarks>
    /// All or nothing. The carousel then stays whole among the unknown components, which is
    /// what stops an edit from erasing the part that was not understood.
    /// </remarks>
    private static List<TemplateCard>? ToCards(TemplateComponentDefinitionPayload carousel)
    {
        // The serializer lets a null into a list whatever the type says, hence the nullable items.
        IReadOnlyList<TemplateCardDefinitionPayload?>? payloads = ReadStrictly(
            carousel,
            carousel.Cards,
            TemplatePartsJsonContext.Default.ListTemplateCardDefinitionPayload);

        if (payloads is not { Count: > 0 })
        {
            return null;
        }

        var cards = new List<TemplateCard>(payloads.Count);

        foreach (var payload in payloads)
        {
            TemplateHeader? header = null;
            TemplateBody? body = null;
            List<TemplateButton>? buttons = null;

            foreach (TemplateComponentDefinitionPayload? component in payload?.Components ?? [])
            {
                if (component is null or { Extra.Count: > 0 })
                {
                    return null;
                }

                switch (component.Type?.ToUpperInvariant())
                {
                    case "HEADER" when header is null:
                        header = ToHeader(component);
                        break;

                    case "BODY" when body is null:
                        body = ToBody(component);
                        break;

                    case "BUTTONS" when buttons is null
                        && component.Buttons is { } declared
                        && !declared.Contains(null!):
                        buttons = [.. declared.Select(ToButton)];
                        break;

                    default:
                        return null;
                }
            }

            if (header is null || buttons?.Any(button => button.Kind == TemplateButtonKind.Unknown) == true)
            {
                return null;
            }

            cards.Add(new TemplateCard { Header = header, Body = body, Buttons = buttons ?? [] });
        }

        return cards;
    }

    /// <remarks>
    /// Meta spells the same four ratings two ways depending on which endpoint you ask, so
    /// both spellings are accepted — as they are for the webhook that reports the same thing.
    /// </remarks>
    internal static TemplateQuality ParseQuality(string? score) => score?.ToUpperInvariant() switch
    {
        "GREEN" or "HIGH" => TemplateQuality.Green,
        "YELLOW" or "MEDIUM" => TemplateQuality.Yellow,
        "RED" or "LOW" => TemplateQuality.Red,
        "UNKNOWN" or "PENDING" => TemplateQuality.Pending,
        _ => TemplateQuality.Unknown,
    };

    public static TemplateCategory ParseCategory(string? category) =>
        category?.ToUpperInvariant() switch
        {
            "AUTHENTICATION" => TemplateCategory.Authentication,
            "MARKETING" => TemplateCategory.Marketing,
            "UTILITY" => TemplateCategory.Utility,
            _ => TemplateCategory.Unknown,
        };

    public static TemplateStatus ParseStatus(string? status) =>
        status?.ToUpperInvariant() switch
        {
            "PENDING" or "IN_REVIEW" => TemplateStatus.Pending,
            "APPROVED" or "ACTIVE" => TemplateStatus.Approved,
            "REJECTED" => TemplateStatus.Rejected,
            "PAUSED" => TemplateStatus.Paused,
            "DISABLED" => TemplateStatus.Disabled,
            "IN_APPEAL" or "PENDING_APPEAL" or "APPEAL_REQUESTED" => TemplateStatus.InAppeal,
            "PENDING_DELETION" => TemplateStatus.PendingDeletion,
            "DELETED" => TemplateStatus.Deleted,
            "ARCHIVED" => TemplateStatus.Archived,
            "LIMIT_EXCEEDED" => TemplateStatus.LimitExceeded,
            _ => TemplateStatus.Unknown,
        };

    public static string ToWire(TemplateCategory category) => category switch
    {
        TemplateCategory.Authentication => "AUTHENTICATION",
        TemplateCategory.Marketing => "MARKETING",
        TemplateCategory.Utility => "UTILITY",
        _ => throw new ArgumentException(
            $"'{category}' is not a category the Cloud API accepts.",
            nameof(category)),
    };

    public static string ToWire(TemplateStatus status) => status switch
    {
        TemplateStatus.Pending => "PENDING",
        TemplateStatus.Approved => "APPROVED",
        TemplateStatus.Rejected => "REJECTED",
        TemplateStatus.Paused => "PAUSED",
        TemplateStatus.Disabled => "DISABLED",
        TemplateStatus.InAppeal => "IN_APPEAL",
        TemplateStatus.PendingDeletion => "PENDING_DELETION",
        TemplateStatus.Deleted => "DELETED",
        TemplateStatus.Archived => "ARCHIVED",
        TemplateStatus.LimitExceeded => "LIMIT_EXCEEDED",
        _ => throw new ArgumentException(
            $"'{status}' is not a status the Cloud API filters on.",
            nameof(status)),
    };

    private static TemplateComponentDefinitionPayload ToPayload(
        TemplateHeader header,
        TemplateParameterFormat format) =>
        header.Format switch
        {
            TemplateHeaderFormat.Text => new TemplateComponentDefinitionPayload
            {
                Type = "HEADER",
                Format = "TEXT",
                Text = header.Text,
                Example = HeaderExample(header.Examples, format),
            },
            // Both are named only when the template is sent, so there is no sample.
            TemplateHeaderFormat.Location or TemplateHeaderFormat.Product => new TemplateComponentDefinitionPayload
            {
                Type = "HEADER",
                Format = header.Format.ToString().ToUpperInvariant(),
            },
            _ => new TemplateComponentDefinitionPayload
            {
                Type = "HEADER",
                Format = header.Format.ToString().ToUpperInvariant(),
                Example = new TemplateExamplePayload
                {
                    HeaderHandle = header.MediaHandle is { } handle ? [handle] : null,
                },
            },
        };

    private static TemplateExamplePayload? HeaderExample(
        IReadOnlyList<TemplateParameterExample> examples,
        TemplateParameterFormat format)
    {
        if (examples.Count == 0)
        {
            return null;
        }

        return format == TemplateParameterFormat.Named
            ? new TemplateExamplePayload { HeaderTextNamedParams = [.. examples.Select(ToNamed)] }
            : new TemplateExamplePayload { HeaderText = [.. examples.Select(e => e.Value)] };
    }

    private static TemplateExamplePayload? BodyExample(
        IReadOnlyList<TemplateParameterExample> examples,
        TemplateParameterFormat format)
    {
        if (examples.Count == 0)
        {
            return null;
        }

        // The positional body example is a list of lists: one inner list per example set,
        // and Meta only ever reviews the first.
        return format == TemplateParameterFormat.Named
            ? new TemplateExamplePayload { BodyTextNamedParams = [.. examples.Select(ToNamed)] }
            : new TemplateExamplePayload { BodyText = [[.. examples.Select(e => e.Value)]] };
    }

    private static TemplateNamedExamplePayload ToNamed(TemplateParameterExample example) => new()
    {
        ParamName = example.Name,
        Example = example.Value,
    };

    /// <remarks>
    /// Built through the internal constructor rather than the public factories: those
    /// validate, and Meta does not promise to send a media handle back with a template it
    /// stored months ago. Failing here would take down the whole listing over one component.
    /// </remarks>
    private static TemplateHeader? ToHeader(TemplateComponentDefinitionPayload component) =>
        component.Format?.ToUpperInvariant() switch
        {
            "TEXT" => new TemplateHeader(TemplateHeaderFormat.Text)
            {
                Text = component.Text,
                Examples = ReadHeaderExamples(component.Example),
            },
            "IMAGE" => new TemplateHeader(TemplateHeaderFormat.Image) { MediaHandle = FirstHandle(component) },
            "VIDEO" => new TemplateHeader(TemplateHeaderFormat.Video) { MediaHandle = FirstHandle(component) },
            "DOCUMENT" => new TemplateHeader(TemplateHeaderFormat.Document) { MediaHandle = FirstHandle(component) },
            "LOCATION" => new TemplateHeader(TemplateHeaderFormat.Location),
            "PRODUCT" => new TemplateHeader(TemplateHeaderFormat.Product),
            _ => null,
        };

    private static string? FirstHandle(TemplateComponentDefinitionPayload component) =>
        component.Example?.HeaderHandle is { Count: > 0 } handles ? handles[0] : null;

    private static IReadOnlyList<TemplateParameterExample> ReadHeaderExamples(
        TemplateExamplePayload? example)
    {
        if (example?.HeaderTextNamedParams is { Count: > 0 } named)
        {
            return [.. named.Select(n => new TemplateParameterExample(n.Example ?? string.Empty, n.ParamName))];
        }

        return example?.HeaderText is { Count: > 0 } positional
            ? [.. positional.Select(value => new TemplateParameterExample(value))]
            : [];
    }

    private static IReadOnlyList<TemplateParameterExample> ReadBodyExamples(
        TemplateExamplePayload? example)
    {
        if (example?.BodyTextNamedParams is { Count: > 0 } named)
        {
            return [.. named.Select(n => new TemplateParameterExample(n.Example ?? string.Empty, n.ParamName))];
        }

        return example?.BodyText is { Count: > 0 } positional
            ? [.. positional[0].Select(value => new TemplateParameterExample(value))]
            : [];
    }

    private static TemplateButtonDefinitionPayload ToPayload(TemplateButton button) => button.Kind switch
    {
        TemplateButtonKind.QuickReply => new TemplateButtonDefinitionPayload
        {
            Type = "QUICK_REPLY",
            Text = button.Text,
        },
        TemplateButtonKind.Url => new TemplateButtonDefinitionPayload
        {
            Type = "URL",
            Text = button.Text,
            Url = button.Url,
            Example = button.UrlExample is { } example
                ? new TemplateButtonExamplePayload { Values = [example] }
                : null,
        },
        TemplateButtonKind.PhoneNumber => new TemplateButtonDefinitionPayload
        {
            Type = "PHONE_NUMBER",
            Text = button.Text,
            PhoneNumber = button.PhoneNumber,
        },
        TemplateButtonKind.CopyCode => new TemplateButtonDefinitionPayload
        {
            Type = "COPY_CODE",
            // A bare string here, not a list, unlike every other button's example.
            Example = new TemplateButtonExamplePayload { Value = button.CopyCodeExample },
        },
        TemplateButtonKind.VoiceCall => new TemplateButtonDefinitionPayload
        {
            Type = "VOICE_CALL",
            Text = button.Text,
        },
        TemplateButtonKind.Product => new TemplateButtonDefinitionPayload { Type = "SPM", Text = button.Text },
        TemplateButtonKind.ProductList => new TemplateButtonDefinitionPayload { Type = "MPM", Text = button.Text },
        TemplateButtonKind.Catalog => new TemplateButtonDefinitionPayload { Type = "CATALOG", Text = button.Text },
        TemplateButtonKind.OneTimePassword => OtpToPayload(button),
        TemplateButtonKind.Flow => FlowToPayload(button),
        _ => throw new ArgumentException(
            $"'{button.Kind}' is not a button the Cloud API accepts.",
            nameof(button)),
    };

    private static TemplateButtonDefinitionPayload OtpToPayload(TemplateButton button)
    {
        var otp = button.OneTimePassword ?? throw new ArgumentException(
            "A one-time-passcode button has to say how the code is delivered. Build one with " +
            $"{nameof(TemplateButton)}.{nameof(TemplateButton.CopyOneTimePassword)} or " +
            $"{nameof(TemplateButton.AutofillOneTimePassword)}.",
            nameof(button));

        return new TemplateButtonDefinitionPayload
        {
            Type = "OTP",
            Text = button.Text,
            OtpType = otp.Delivery switch
            {
                OneTimePasswordDelivery.CopyCode => "COPY_CODE",
                OneTimePasswordDelivery.OneTap => "ONE_TAP",
                OneTimePasswordDelivery.ZeroTap => "ZERO_TAP",
                _ => throw new ArgumentException(
                    $"'{otp.Delivery}' is not a passcode delivery the Cloud API accepts.",
                    nameof(button)),
            },
            AutofillText = otp.AutofillText,
            // The newer of the two shapes. Meta reads the older package_name and
            // signature_hash pair as a one-app list, so there is nothing to gain by sending it.
            SupportedApps = otp.SupportedApps.Count == 0
                ? null
                : [.. otp.SupportedApps.Select(app => new TemplateApplicationPayload
                {
                    PackageName = app.PackageName,
                    SignatureHash = app.SignatureHash,
                })],
            ZeroTapTermsAccepted = otp.ZeroTapTermsAccepted,
        };
    }

    private static TemplateButtonDefinitionPayload FlowToPayload(TemplateButton button)
    {
        var flow = button.Flow ?? throw new ArgumentException(
            "A Flow button has to say which Flow it opens. Build one with " +
            $"{nameof(TemplateButton)}.{nameof(TemplateButton.FlowById)}, " +
            $"{nameof(TemplateButton.FlowByName)} or {nameof(TemplateButton.FlowFromJson)}.",
            nameof(button));

        if (flow is { Id: null, Name: null, Json: null })
        {
            throw new ArgumentException(
                "A Flow button names its Flow by id, by name or by its JSON, and this one has " +
                "none of them.",
                nameof(button));
        }

        return new TemplateButtonDefinitionPayload
        {
            Type = "FLOW",
            Text = button.Text,
            // Meta takes exactly one of the three.
            FlowId = flow.Id,
            FlowName = flow.Id is null ? flow.Name : null,
            FlowJson = flow.Id is null && flow.Name is null ? flow.Json : null,
            FlowAction = flow.Action switch
            {
                FlowAction.Navigate => "navigate",
                FlowAction.DataExchange => "data_exchange",
                null when flow.RawAction is null => null,
                // Left out, it would turn into Meta's default without anyone asking for that.
                _ => throw new ArgumentException(
                    $"'{flow.RawAction ?? flow.Action.ToString()}' is not a Flow action this " +
                    "library can write back.",
                    nameof(button)),
            },
            NavigateScreen = flow.Screen,
        };
    }

    private static TemplateFlow ToFlow(TemplateButtonDefinitionPayload payload) => new()
    {
        Id = payload.FlowId,
        Name = payload.FlowName,
        Json = payload.FlowJson,
        // Upper case in one of Meta's references and lower case in the other.
        Action = payload.FlowAction?.ToUpperInvariant() switch
        {
            "NAVIGATE" => FlowAction.Navigate,
            "DATA_EXCHANGE" => FlowAction.DataExchange,
            _ => null,
        },
        RawAction = payload.FlowAction,
        Screen = payload.NavigateScreen,
    };

    private static TemplateOneTimePassword ToOtp(TemplateButtonDefinitionPayload payload)
    {
        var apps = new List<TemplateApplication>();

        foreach (var app in payload.SupportedApps ?? [])
        {
            apps.Add(new TemplateApplication(app.PackageName ?? string.Empty, app.SignatureHash ?? string.Empty));
        }

        // The shape Meta used before supported_apps, still returned for templates created
        // under it. Folded into the list so a caller only has one place to look.
        if (apps.Count == 0 && payload.PackageName is { } package)
        {
            apps.Add(new TemplateApplication(package, payload.SignatureHash ?? string.Empty));
        }

        return new TemplateOneTimePassword
        {
            Delivery = payload.OtpType?.ToUpperInvariant() switch
            {
                "COPY_CODE" => OneTimePasswordDelivery.CopyCode,
                "ONE_TAP" => OneTimePasswordDelivery.OneTap,
                "ZERO_TAP" => OneTimePasswordDelivery.ZeroTap,
                _ => OneTimePasswordDelivery.Unknown,
            },
            RawDelivery = payload.OtpType,
            AutofillText = payload.AutofillText,
            SupportedApps = apps,
            ZeroTapTermsAccepted = payload.ZeroTapTermsAccepted,
        };
    }

    /// <inheritdoc cref="ToHeader" path="/remarks" />
    private static TemplateButton ToButton(TemplateButtonDefinitionPayload payload) =>
        payload.Type?.ToUpperInvariant() switch
        {
            "QUICK_REPLY" => new TemplateButton(TemplateButtonKind.QuickReply) { Text = payload.Text },
            "URL" => new TemplateButton(TemplateButtonKind.Url)
            {
                Text = payload.Text,
                Url = payload.Url,
                UrlExample = payload.Example?.First,
            },
            "PHONE_NUMBER" => new TemplateButton(TemplateButtonKind.PhoneNumber)
            {
                Text = payload.Text,
                PhoneNumber = payload.PhoneNumber,
            },
            "COPY_CODE" => new TemplateButton(TemplateButtonKind.CopyCode)
            {
                Text = payload.Text,
                CopyCodeExample = payload.Example?.First,
            },
            "VOICE_CALL" => new TemplateButton(TemplateButtonKind.VoiceCall) { Text = payload.Text },
            "SPM" => new TemplateButton(TemplateButtonKind.Product) { Text = payload.Text },
            "MPM" => new TemplateButton(TemplateButtonKind.ProductList) { Text = payload.Text },
            "CATALOG" => new TemplateButton(TemplateButtonKind.Catalog) { Text = payload.Text },
            "OTP" => new TemplateButton(TemplateButtonKind.OneTimePassword)
            {
                Text = payload.Text,
                OneTimePassword = ToOtp(payload),
            },
            "FLOW" => new TemplateButton(TemplateButtonKind.Flow)
            {
                Text = payload.Text,
                Flow = ToFlow(payload),
            },
            _ => TemplateButton.FromUnknown(payload.Type, payload.Text),
        };
}
