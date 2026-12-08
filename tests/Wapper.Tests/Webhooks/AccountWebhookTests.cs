using System.Text.Json;
using Wapper.PhoneNumbers;
using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// The account webhook carries policy violations, restrictions, offboarding and deletion —
/// the things an application has to act on and cannot learn any other way. It used to arrive
/// as <see cref="UnknownEvent"/>.
/// </summary>
public class AccountWebhookTests
{
    private static string Delivery(string value) => $$"""
        {
          "object": "whatsapp_business_account",
          "entry": [{
            "id": "102290129340398",
            "time": 1755000000,
            "changes": [{ "field": "account_update", "value": {{value}} }]
          }]
        }
        """;

    [Fact]
    public void A_number_sent_as_a_bare_string_is_read()
    {
        // Meta's own documented example, and what its test delivery sends.
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """{"event":"VERIFIED_ACCOUNT","phone_number":"16505551111"}"""));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.VerifiedAccount, update.Event);
        Assert.Equal("16505551111", update.PhoneNumber);
        // Account-level: nothing in the payload names a phone number id.
        Assert.Equal("102290129340398", update.BusinessAccountId);
        Assert.Empty(update.PhoneNumberId);
    }

    [Fact]
    public void Accepted_Marketing_Messages_API_terms_name_the_account_from_waba_info()
    {
        // Meta's sample, verbatim: the entry is a business portfolio, the account is in
        // waba_info.
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[{"id":"2949482758682047","time":1744823932,
              "changes":[{"field":"account_update","value":{"event":"MM_LITE_TERMS_SIGNED",
                "waba_info":{"owner_business_id":"2329417887457253","waba_id":"980198427658004"}}}]}]}
            """);

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.MarketingMessagesTermsSigned, update.Event);
        Assert.Equal("980198427658004", update.BusinessAccountId);
        Assert.Equal("2329417887457253", update.OwnerBusinessId);
        Assert.Equal("2949482758682047", update.EntryId);
    }

    [Fact]
    public void A_partner_event_names_the_customer_account_the_same_way()
    {
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[{"id":"2949482758682047","time":1744823932,
              "changes":[{"field":"account_update","value":{"event":"PARTNER_ADDED",
                "waba_info":{"waba_id":"980198427658004","owner_business_id":"2329417887457253",
                             "solution_id":"1715120619246906"}}}]}]}
            """);

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.PartnerAdded, update.Event);
        Assert.Equal("980198427658004", update.BusinessAccountId);
        Assert.Equal("2949482758682047", update.EntryId);
    }

    [Fact]
    public void An_update_without_waba_info_keeps_the_entry_as_its_account()
    {
        var update = Assert.IsType<AccountUpdated>(Assert.Single(WhatsAppWebhookParser.Parse(
            Delivery("""{"event":"ACCOUNT_DELETED"}"""))));

        Assert.Equal("102290129340398", update.BusinessAccountId);
        Assert.Equal("102290129340398", update.EntryId);
        Assert.Null(update.OwnerBusinessId);
    }

    [Fact]
    public void A_number_sent_as_an_object_is_read()
    {
        // The same field, the other shape. Both are live, and reading only one of them throws
        // on the other or loses it.
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """
            {"event":"PHONE_NUMBER_QUALITY_UPDATE","current_limit":"TIER_1K",
             "phone_number":{"display_phone_number":"77000231088","quality_rating":"RED"}}
            """));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.PhoneNumberQualityUpdate, update.Event);
        Assert.Equal("77000231088", update.PhoneNumber);
        Assert.Equal(PhoneNumberQuality.Red, update.QualityRating);
        Assert.Equal(MessagingLimitTier.Tier1K, update.CurrentLimit);
    }

    [Fact]
    public void A_rating_and_a_limit_this_library_does_not_know_arrive_as_Meta_wrote_them()
    {
        // Parsing to Unknown and keeping nothing means digging the value back out of the raw
        // body for one field — which is the thing the raw strings were added to stop.
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """
            {"event":"PHONE_NUMBER_QUALITY_UPDATE","current_limit":"TIER_500K",
             "phone_number":{"display_phone_number":"77000231088","quality_rating":"CHARTREUSE"}}
            """));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(PhoneNumberQuality.Unknown, update.QualityRating);
        Assert.Equal("CHARTREUSE", update.RawQualityRating);
        Assert.Equal(MessagingLimitTier.Unknown, update.CurrentLimit);
        Assert.Equal("TIER_500K", update.RawCurrentLimit);
    }

    [Fact]
    public void A_disablement_carries_the_ban_state()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """
            {"event":"DISABLED_UPDATE",
             "ban_info":{"waba_ban_state":"SCHEDULE_FOR_DISABLE","waba_ban_date":"2026-09-14"}}
            """));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.DisabledUpdate, update.Event);
        Assert.Equal("SCHEDULE_FOR_DISABLE", update.BanState);
        Assert.Equal("2026-09-14", update.BanDate);
    }

    [Fact]
    public void A_restriction_says_what_was_taken_away_and_until_when()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """
            {"event":"ACCOUNT_RESTRICTION",
             "restriction_info":[{"restriction_type":"RESTRICTED_BIZ_INITIATED_MESSAGING",
                                  "expiration":1641330498},
                                 {"restriction_type":"RESTRICTED_ADD_PHONE_NUMBER_ACTION",
                                  "expiration":1641330498}]}
            """));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.AccountRestriction, update.Event);
        Assert.Equal(2, update.Restrictions.Count);
        Assert.Equal("RESTRICTED_BIZ_INITIATED_MESSAGING", update.Restrictions[0].Type);
        Assert.Equal(
            DateTimeOffset.FromUnixTimeSeconds(1641330498),
            update.Restrictions[0].ExpiresAt);
    }

    [Fact]
    public void A_violation_carries_the_policy_that_was_broken()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """{"event":"ACCOUNT_VIOLATION","violation_info":{"violation_type":"ADULT"}}"""));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.AccountViolation, update.Event);
        Assert.Equal("ADULT", update.ViolationType);
    }

    [Fact]
    public void An_event_this_library_does_not_know_keeps_its_body()
    {
        // Half this field is only meaningful to a Solution Partner, and Meta adds to it
        // faster than it documents it. Those arrive typed but unparsed rather than dropped.
        var events = WhatsAppWebhookParser.Parse(Delivery(
            """
            {"event":"VOLUME_BASED_PRICING_TIER_UPDATE",
             "volume_tier_info":{"tier":"TIER_2","pricing_category":"MARKETING"}}
            """));

        var update = Assert.IsType<AccountUpdated>(Assert.Single(events));

        Assert.Equal(AccountUpdateEvent.Unknown, update.Event);
        Assert.Equal("VOLUME_BASED_PRICING_TIER_UPDATE", update.RawEvent);

        var value = JsonDocument.Parse(update.Json).RootElement;
        Assert.Equal("TIER_2", value.GetProperty("volume_tier_info").GetProperty("tier").GetString());
    }
}
