using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// Customers with a username, whose phone number Meta may leave out of every webhook. The
/// payloads follow the examples and the identifier tables in Meta's business-scoped user id
/// guide.
/// </summary>
public class BusinessScopedUserIdTests
{
    private const string Phone = "16505551234";
    private const string UserId = "US.13491208655302741918";
    private const string ParentUserId = "US.ENT.11815799212886844830";

    private static WhatsAppEvent Parse(string value, string field = "messages") =>
        Assert.Single(WhatsAppWebhookParser.Parse($$$"""
            {"object":"whatsapp_business_account","entry":[{"id":"102290129340398","changes":[
             {"field":"{{{field}}}","value":{"messaging_product":"whatsapp",
              "metadata":{"display_phone_number":"15550783881","phone_number_id":"106540352242922"},
              {{{value}}}}}]}]}
            """));

    [Fact]
    public void A_message_whose_number_is_withheld_is_answered_at_the_user_id()
    {
        var message = Assert.IsType<TextMessage>(Parse($$$"""
            "contacts":[{"profile":{"name":"Sheena Nelson","username":"realsheenanelson"},
                         "user_id":"{{{UserId}}}","parent_user_id":"{{{ParentUserId}}}"}],
            "messages":[{"from_user_id":"{{{UserId}}}","from_parent_user_id":"{{{ParentUserId}}}",
                         "id":"wamid.A","timestamp":"1749416383","type":"text",
                         "text":{"body":"Does it come in another color?"}}]
            """));

        Assert.Equal(UserId, message.From);
        Assert.Null(message.FromPhoneNumber);
        Assert.Equal(UserId, message.FromUserId);
        Assert.Equal(ParentUserId, message.FromParentUserId);
        Assert.Equal("Sheena Nelson", message.ProfileName);
        Assert.Equal("realsheenanelson", message.Username);
        Assert.Equal("Does it come in another color?", message.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("realsheenanelson")]
    public void A_message_whose_number_is_shared_is_answered_at_the_number(string? username)
    {
        var profile = username is null ? "" : $",\"username\":\"{username}\"";

        var message = Assert.IsType<TextMessage>(Parse($$$"""
            "contacts":[{"profile":{"name":"Sheena Nelson"{{{profile}}}},"wa_id":"{{{Phone}}}","user_id":"{{{UserId}}}"}],
            "messages":[{"from":"{{{Phone}}}","from_user_id":"{{{UserId}}}",
                         "id":"wamid.A","timestamp":"1749416383","type":"text","text":{"body":"hi"}}]
            """));

        Assert.Equal(Phone, message.From);
        Assert.Equal(Phone, message.FromPhoneNumber);
        Assert.Equal(UserId, message.FromUserId);
        Assert.Null(message.FromParentUserId);
        Assert.Equal("Sheena Nelson", message.ProfileName);
        Assert.Equal(username, message.Username);
    }

    [Fact]
    public void A_missing_number_on_both_sides_does_not_match_a_strangers_profile()
    {
        var message = Assert.IsType<TextMessage>(Parse($$$"""
            "contacts":[{"profile":{"name":"Somebody Else"},"user_id":"US.1"}],
            "messages":[{"from_user_id":"{{{UserId}}}","id":"wamid.A","timestamp":"1749416383",
                         "type":"text","text":{"body":"hi"}}]
            """));

        Assert.Null(message.ProfileName);
    }

    [Theory]
    // Sent to a number: both ids. Sent to a user id: the number only when it can be shared.
    [InlineData("delivered", Phone, UserId, null, Phone)]
    [InlineData("delivered", Phone, UserId, ParentUserId, Phone)]
    [InlineData("read", null, UserId, ParentUserId, UserId)]
    [InlineData("sent", null, UserId, null, UserId)]
    // A failure names only what the message was sent to.
    [InlineData("failed", Phone, null, null, Phone)]
    [InlineData("failed", null, UserId, null, UserId)]
    [InlineData("failed", null, null, ParentUserId, ParentUserId)]
    public void A_status_names_its_recipient_whichever_ids_it_carries(
        string status,
        string? phone,
        string? userId,
        string? parentUserId,
        string recipient)
    {
        var ids = string.Concat(
            phone is null ? null : $",\"recipient_id\":\"{phone}\"",
            userId is null ? null : $",\"recipient_user_id\":\"{userId}\"",
            parentUserId is null ? null : $",\"recipient_parent_user_id\":\"{parentUserId}\"");

        var changed = Assert.IsType<MessageStatusChanged>(Parse(
            $$$""" "statuses":[{"id":"wamid.A","status":"{{{status}}}","timestamp":"1750030073"{{{ids}}}}] """));

        Assert.Equal("wamid.A", changed.MessageId);
        Assert.Equal(status, changed.RawStatus);
        Assert.Equal(recipient, changed.RecipientId);
        Assert.Equal(userId, changed.RecipientUserId);
        Assert.Equal(parentUserId, changed.RecipientParentUserId);
    }

    [Fact]
    public void A_changed_number_carries_both_user_ids()
    {
        var system = Assert.IsType<SystemMessage>(Parse($$$"""
            "messages":[{"from":"{{{Phone}}}","id":"wamid.A","timestamp":"1749416383","type":"system",
              "system":{"body":"User A changed from 16505551234 to 16505555678","wa_id":"16505555678",
                        "user_id":"US.2","previous_user_id":"{{{UserId}}}","type":"user_changed_number"}}]
            """));

        Assert.Equal("user_changed_number", system.Kind);
        Assert.Equal(Phone, system.From);
        Assert.Equal(UserId, system.FromUserId);
        Assert.Equal("16505555678", system.NewWhatsAppId);
        Assert.Equal("US.2", system.NewUserId);
        Assert.Equal(UserId, system.PreviousUserId);
    }

    [Theory]
    // Beside the old number, the new id would pair two different identities.
    [InlineData(Phone, Phone)]
    [InlineData(null, "US.2")]
    public void A_new_user_id_is_not_passed_off_as_the_one_the_customer_had(string? phone, string from)
    {
        var sender = phone is null ? null : $"\"from\":\"{phone}\",";

        var system = Assert.IsType<SystemMessage>(Parse($$$"""
            "messages":[{{{{sender}}}"id":"wamid.A","timestamp":"1749416383","type":"system",
              "system":{"user_id":"US.2","type":"user_changed_number"}}]
            """));

        Assert.Equal(from, system.From);
        Assert.Null(system.FromUserId);
        Assert.Equal("US.2", system.NewUserId);
    }

    [Fact]
    public void A_changed_user_id_with_no_number_to_share_is_from_the_customer_as_they_were_known()
    {
        // The message itself names nobody: every identifier is inside `system`.
        var system = Assert.IsType<SystemMessage>(Parse($$$"""
            "messages":[{"id":"wamid.A","timestamp":"1749416383","type":"system",
              "system":{"body":"User changed from {{{UserId}}} to US.2",
                        "user_id":"US.2","previous_user_id":"{{{UserId}}}",
                        "parent_user_id":"US.ENT.2","previous_parent_user_id":"{{{ParentUserId}}}",
                        "type":"user_changed_user_id"}}]
            """));

        Assert.Equal("user_changed_user_id", system.Kind);
        Assert.Equal(UserId, system.From);
        Assert.Null(system.FromPhoneNumber);
        Assert.Null(system.NewWhatsAppId);
        Assert.Equal("US.2", system.NewUserId);
        Assert.Equal(UserId, system.PreviousUserId);
        Assert.Equal("US.ENT.2", system.NewParentUserId);
        Assert.Equal(ParentUserId, system.PreviousParentUserId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_opt_out_whose_number_is_withheld_is_not_lost(bool array)
    {
        var preference = $"""
            "user_id":"{UserId}","parent_user_id":"{ParentUserId}",
            "category":"marketing_messages","value":"stop","timestamp":1731705721
            """;

        var change = Assert.IsType<MarketingPreferenceChanged>(Parse(
            array ? $$$""" "user_preferences":[{{{{preference}}}}] """ : preference,
            "user_preferences"));

        Assert.Equal(UserId, change.WhatsAppId);
        Assert.Equal(UserId, change.UserId);
        Assert.Equal(ParentUserId, change.ParentUserId);
        Assert.Equal(MarketingPreference.Stop, change.Preference);
    }

    [Fact]
    public void A_message_that_names_nobody_is_still_reported()
    {
        var unknown = Assert.IsType<UnknownEvent>(Parse("""
            "messages":[{"id":"wamid.A","timestamp":"1749416383","type":"text","text":{"body":"hi"}}]
            """));

        Assert.Contains("wamid.A", unknown.Json, StringComparison.Ordinal);
    }
}
