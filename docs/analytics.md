# Analytics

Four metrics, all against the WhatsApp Business Account:

```csharp
var conversations = await whatsApp.Analytics.GetConversationsAsync(
    new ConversationAnalyticsQuery
    {
        Start = DateTimeOffset.UtcNow.AddDays(-30),
        End = DateTimeOffset.UtcNow,
        Granularity = AnalyticsGranularity.Day,
        Dimensions = [ConversationDimension.ConversationCategory, ConversationDimension.Country],
    },
    ct);
```

`GetMessagingAsync` counts messages sent and delivered. `GetConversationsAsync` counts
conversations and what they cost. `GetPricingAsync` counts delivered messages by the rate they
were charged at — and it is the only place volume tiers are visible, since no webhook reports
them. `GetTemplatesAsync` is per template: sent, delivered, read, and buttons pressed.

Things worth knowing:

- **Meta spells the same granularity two ways.** `DAY` and `MONTH` for messaging, `DAILY` and
  `MONTHLY` for conversations and pricing, and each rejects the other's word for it. One
  `AnalyticsGranularity` here, translated per metric.
- **A filter left unset means "all of them".** That is Meta's own default, so nothing is sent.
- **`Dimensions` decides what comes back.** Without them the answer is one number per time
  slice; the breakdown fields on the data points are only filled in for dimensions that were
  asked for.
- **Cost is not reported for an account billed through a Solution Partner**, and asking for
  cost and nothing else makes such an account answer with an explanation instead of a figure.
- **Template clicks and cost are not numbers.** Clicks are counted per button, and cost arrives
  as several figures at once — amount spent, cost per delivery, cost per click.
- **Lookback is a year**, and 90 days for templates. Ten templates per read.

A backwards range is refused here rather than sent: Meta answers one with an empty result,
which reads exactly like a quiet week.

## Marketing through the Marketing Messages API

Pricing analytics tell the two marketing paths apart. `PricingCategory.MarketingLite` is a
marketing message sent through the Marketing Messages API, `MarketingLiteDynamic` one sent
there with a max price, and plain `Marketing` one that went through the Cloud API — including
a `SendMarketingTemplateAsync` that fell back to it because the account had not finished
onboarding. Marketing volume still billed as `Marketing` is traffic that stops working once
the Cloud API refuses marketing templates.

```csharp
var pricing = await whatsApp.Analytics.GetPricingAsync(
    new PricingAnalyticsQuery
    {
        Start = DateTimeOffset.UtcNow.AddDays(-30),
        End = DateTimeOffset.UtcNow,
        Granularity = AnalyticsGranularity.Day,
        Categories = [PricingCategory.Marketing, PricingCategory.MarketingLite, PricingCategory.MarketingLiteDynamic],
        Dimensions = [PricingDimension.PricingCategory],
    },
    ct);
```

Clicks and the conversions a Meta Pixel or the Conversions API recorded are not reported here.
They come from the Marketing API's Insights endpoint, keyed by the ad a marketing template is
linked to: `Templates.GetAdLinksAsync` reads it. The Insights API itself is outside this
library.

