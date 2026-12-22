using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

public class WebhookParserTests
{
    private static string Delivery(string value) => $$"""
        {
          "object": "whatsapp_business_account",
          "entry": [{
            "id": "WABA_ID",
            "changes": [{
              "field": "messages",
              "value": {
                "messaging_product": "whatsapp",
                "metadata": {
                  "display_phone_number": "15550001111",
                  "phone_number_id": "106540352242922"
                },
                {{value}}
              }
            }]
          }]
        }
        """;

    [Fact]
    public void A_text_message_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "contacts": [{"profile": {"name": "Ada"}, "wa_id": "79000000001"}],
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "text",
              "text": {"body": "hello there"}
            }]
            """));

        var message = Assert.IsType<TextMessage>(Assert.Single(events));

        Assert.Equal("hello there", message.Text);
        Assert.Equal("79000000001", message.From);
        Assert.Equal("wamid.HBgL", message.Id);
        Assert.Equal("Ada", message.ProfileName);
        Assert.Equal("106540352242922", message.PhoneNumberId);
        Assert.Equal("15550001111", message.DisplayPhoneNumber);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1755000000), message.Timestamp);
        Assert.Null(message.GroupId);
    }

    [Theory]
    [InlineData("""
        "type": "text", "text": {"body": "hello all"}
        """, typeof(TextMessage))]
    [InlineData("""
        "type": "unsupported", "errors": [{"code": 130501, "title": "Unsupported message type"}]
        """, typeof(UnsupportedMessage))]
    [InlineData("""
        "type": "something_new"
        """, typeof(UnknownMessage))]
    public void A_group_message_names_its_group_and_the_participant(string content, Type type)
    {
        // Read as a private message, the answer to it would go to the participant alone.
        var events = WhatsAppWebhookParser.Parse(Delivery($$"""
            "messages": [{
              "from": "79000000001",
              "from_user_id": "US.13491208655302741918",
              "group_id": "Y2FwaV9ncm91cDox",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              {{content}}
            }]
            """));

        var message = Assert.IsAssignableFrom<IncomingMessage>(Assert.Single(events));

        Assert.IsType(type, message);
        Assert.Equal("Y2FwaV9ncm91cDox", message.GroupId);
        Assert.Equal("79000000001", message.From);
    }

    [Fact]
    public void An_identity_change_notice_is_surfaced_in_either_spelling()
    {
        // Meta's SDK types acknowledged and created_timestamp as strings while the platform
        // documentation shows a boolean and a number; an account that switched the check on
        // did so to act on exactly this notice.
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "text",
              "text": {"body": "hello"},
              "identity": {"acknowledged": "true", "created_timestamp": "1754000000", "hash": "Sjvjlx8G6Z0="}
            }]
            """));

        var identity = Assert.IsType<TextMessage>(Assert.Single(events)).Identity!;

        Assert.Equal("Sjvjlx8G6Z0=", identity.KeyHash);
        Assert.Equal(true, identity.Acknowledged);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1754000000), identity.CreatedAt);
    }

    [Fact]
    public void An_unsupported_message_keeps_every_error_it_arrived_with()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "unsupported",
              "errors": [{"code": 131051, "title": "Message type unknown"},
                         {"code": 131052, "title": "Media download error"}]
            }]
            """));

        var message = Assert.IsType<UnsupportedMessage>(Assert.Single(events));

        Assert.Equal([131051, 131052], message.Errors.Select(e => e.Code));
        // The convenience view is the first error, which is usually the only one.
        Assert.Equal(131051, message.Error!.Code);
    }

    [Fact]
    public void A_message_without_its_own_timestamp_falls_back_to_the_delivery_time()
    {
        var events = WhatsAppWebhookParser.Parse("""
            {
              "object": "whatsapp_business_account",
              "entry": [{
                "id": "WABA_ID",
                "time": 1755000000,
                "changes": [{
                  "field": "messages",
                  "value": {
                    "messaging_product": "whatsapp",
                    "metadata": {"display_phone_number": "1555", "phone_number_id": "106540352242922"},
                    "messages": [{"from": "79000000001", "id": "wamid.HBgL", "type": "text",
                                  "text": {"body": "hello"}}]
                  }
                }]
              }]
            }
            """);

        var message = Assert.IsType<TextMessage>(Assert.Single(events));

        // Better the delivery time than the year one, which nothing downstream can tell
        // from data corruption.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1755000000), message.Timestamp);
    }

    [Fact]
    public void A_quoted_reply_carries_the_message_it_answers()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "text",
              "context": {"from": "15550001111", "id": "wamid.OURS"},
              "text": {"body": "yes"}
            }]
            """));

        Assert.Equal("wamid.OURS", Assert.IsType<TextMessage>(Assert.Single(events)).ReplyToMessageId);
    }

    [Theory]
    [InlineData("image", IncomingMediaKind.Image)]
    [InlineData("audio", IncomingMediaKind.Audio)]
    [InlineData("video", IncomingMediaKind.Video)]
    [InlineData("document", IncomingMediaKind.Document)]
    [InlineData("sticker", IncomingMediaKind.Sticker)]
    public void Media_messages_are_parsed(string type, IncomingMediaKind expected)
    {
        var events = WhatsAppWebhookParser.Parse(Delivery($$"""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "{{type}}",
              "{{type}}": {"id": "media-1", "mime_type": "application/octet-stream", "sha256": "abc"}
            }]
            """));

        var message = Assert.IsType<MediaMessage>(Assert.Single(events));

        Assert.Equal(expected, message.Kind);
        // Only the id arrives, never the bytes, and it expires after seven days.
        Assert.Equal("media-1", message.MediaId);
        Assert.Equal("abc", message.Sha256);
    }

    [Fact]
    public void A_voice_note_is_told_apart_from_an_audio_file()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "audio",
              "audio": {"id": "media-1", "mime_type": "audio/ogg; codecs=opus", "voice": true}
            }]
            """));

        Assert.True(Assert.IsType<MediaMessage>(Assert.Single(events)).IsVoice);
    }

    [Fact]
    public void A_reply_button_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "interactive",
              "interactive": {
                "type": "button_reply",
                "button_reply": {"id": "ship:1", "title": "Send it"}
              }
            }]
            """));

        var reply = Assert.IsType<InteractiveReply>(Assert.Single(events));

        Assert.Equal(InteractiveReplyKind.Button, reply.Kind);
        Assert.Equal("ship:1", reply.ReplyId);
        Assert.Equal("Send it", reply.Title);
    }

    [Fact]
    public void A_list_choice_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "interactive",
              "interactive": {
                "type": "list_reply",
                "list_reply": {"id": "9", "title": "09:00", "description": "One hour"}
              }
            }]
            """));

        var reply = Assert.IsType<InteractiveReply>(Assert.Single(events));

        Assert.Equal(InteractiveReplyKind.List, reply.Kind);
        Assert.Equal("One hour", reply.Description);
    }

    [Fact]
    public void A_template_quick_reply_is_not_an_interactive_reply()
    {
        // It arrives as its own message type carrying the payload the template attached,
        // rather than a button id.
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001",
              "id": "wamid.HBgL",
              "timestamp": "1755000000",
              "type": "button",
              "button": {"payload": "STOP", "text": "Unsubscribe"}
            }]
            """));

        var reply = Assert.IsType<TemplateButtonReply>(Assert.Single(events));

        Assert.Equal("STOP", reply.Payload);
        Assert.Equal("Unsubscribe", reply.Text);
    }

    [Fact]
    public void A_reaction_and_its_removal_are_told_apart()
    {
        var added = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
              "type": "reaction", "reaction": {"message_id": "wamid.OURS", "emoji": "👍"}
            }]
            """));
        var removed = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.B", "timestamp": "1755000000",
              "type": "reaction", "reaction": {"message_id": "wamid.OURS", "emoji": ""}
            }]
            """));

        Assert.False(Assert.IsType<ReactionMessage>(Assert.Single(added)).IsRemoved);
        Assert.True(Assert.IsType<ReactionMessage>(Assert.Single(removed)).IsRemoved);
    }

    [Fact]
    public void A_location_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
              "type": "location",
              "location": {"latitude": 51.5007, "longitude": -0.1246, "name": "Big Ben", "address": "London"}
            }]
            """));

        var location = Assert.IsType<LocationMessage>(Assert.Single(events)).Location;

        Assert.Equal(51.5007, location.Latitude);
        Assert.Equal("Big Ben", location.Name);
    }

    [Fact]
    public void A_contact_card_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
              "type": "contacts",
              "contacts": [{
                "name": {"formatted_name": "Ada Lovelace", "first_name": "Ada"},
                "phones": [{"phone": "+44 20 7946 0000", "type": "WORK", "wa_id": "442079460000"}],
                "birthday": "1815-12-10"
              }]
            }]
            """));

        var contact = Assert.Single(Assert.IsType<ContactsMessage>(Assert.Single(events)).Contacts);

        Assert.Equal("Ada Lovelace", contact.Name.FormattedName);
        Assert.Equal("442079460000", Assert.Single(contact.Phones).WhatsAppId);
        Assert.Equal(new DateOnly(1815, 12, 10), contact.Birthday);
    }

    [Fact]
    public void A_delivery_status_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "statuses": [{
              "id": "wamid.OURS",
              "status": "delivered",
              "timestamp": "1755000100",
              "recipient_id": "79000000001",
              "conversation": {"id": "conv-1", "origin": {"type": "utility"}},
              "pricing": {"billable": true, "category": "utility"}
            }]
            """));

        var status = Assert.IsType<MessageStatusChanged>(Assert.Single(events));

        Assert.Equal(MessageDeliveryStatus.Delivered, status.Status);
        Assert.Equal("wamid.OURS", status.MessageId);
        Assert.Equal("conv-1", status.ConversationId);
        Assert.Equal("utility", status.ConversationCategory);
        Assert.True(status.Billable);
    }

    [Theory]
    // What tells a send that stayed on the Marketing Messages API from one that fell back to
    // the Cloud API, which is billed as plain "marketing". The max-price category brings a
    // cost object along that nothing here reads, and must not break the status either.
    [InlineData("marketing_lite", """{"billable": true, "pricing_model": "PMP", "category": "marketing_lite"}""")]
    [InlineData("marketing_lite_dynamic", """{"billable": true, "pricing_model": "PMP", "category": "marketing_lite_dynamic", "type": "regular", "cost": {"amount": 0.035, "currency": "USD"}}""")]
    public void A_Marketing_Messages_API_status_keeps_its_category(string category, string pricing)
    {
        var events = WhatsAppWebhookParser.Parse(Delivery($$$"""
            "statuses": [{
              "id": "wamid.MM",
              "status": "delivered",
              "timestamp": "1755000100",
              "recipient_id": "79000000001",
              "conversation": {"id": "conv-1", "origin": {"type": "{{{category}}}"}},
              "pricing": {{{pricing}}}
            }]
            """));

        var status = Assert.IsType<MessageStatusChanged>(Assert.Single(events));

        Assert.Equal(category, status.ConversationCategory);
        Assert.True(status.Billable);
    }

    [Fact]
    public void A_Marketing_Messages_API_status_without_pricing_falls_back_to_the_origin()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "statuses": [{
              "id": "wamid.MM", "status": "sent", "timestamp": "1755000100",
              "recipient_id": "79000000001",
              "conversation": {"id": "conv-1", "origin": {"type": "marketing_lite"}}
            }]
            """));

        Assert.Equal(
            "marketing_lite",
            Assert.IsType<MessageStatusChanged>(Assert.Single(events)).ConversationCategory);
    }

    [Fact]
    public void A_failed_status_carries_the_reason()
    {
        // A send call only reports that Meta accepted the message. This is the only place a
        // later failure is ever reported.
        var events = WhatsAppWebhookParser.Parse(Delivery($$"""
            "statuses": [{
              "id": "wamid.OURS",
              "status": "failed",
              "timestamp": "1755000100",
              "recipient_id": "79000000001",
              "errors": [{
                "code": {{WhatsAppErrorCodes.UserOptedOut}},
                "title": "Healthy ecosystem",
                "error_data": {"details": "This message was not delivered."}
              }]
            }]
            """));

        var status = Assert.IsType<MessageStatusChanged>(Assert.Single(events));
        var error = Assert.Single(status.Errors);

        Assert.Equal(MessageDeliveryStatus.Failed, status.Status);
        Assert.Equal(WhatsAppErrorCodes.UserOptedOut, error.Code);
        // On a webhook the title is sometimes the whole of what Meta says. There is no
        // `message` on this one at all.
        Assert.Equal("Healthy ecosystem", error.Title);
        Assert.Null(error.Message);
    }

    [Fact]
    public void An_unknown_status_is_kept_rather_than_dropped()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "statuses": [{
              "id": "wamid.OURS", "status": "warp_speed", "timestamp": "1755000100",
              "recipient_id": "79000000001"
            }]
            """));

        var status = Assert.IsType<MessageStatusChanged>(Assert.Single(events));

        Assert.Equal(MessageDeliveryStatus.Unknown, status.Status);
        // Meta adds statuses without warning, so the raw value survives for the application
        // to look at.
        Assert.Equal("warp_speed", status.RawStatus);
    }

    [Fact]
    public void An_unknown_message_type_is_surfaced_with_everything_it_carried()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
              "type": "hologram",
              "hologram": {"important": "payload"}
            }]
            """));

        var message = Assert.IsType<UnknownMessage>(Assert.Single(events));

        // Not the documented `unsupported`: Meta delivered this one whole, and only this
        // library has no type for it. The envelope is read as for any message, and the
        // message object itself survives for the application to read.
        Assert.Equal("hologram", message.Type);
        Assert.Null(message.InteractiveType);
        Assert.Equal("wamid.A", message.Id);
        Assert.Equal("79000000001", message.From);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1755000000), message.Timestamp);

        using var json = System.Text.Json.JsonDocument.Parse(message.Json);
        Assert.Equal("payload", json.RootElement.GetProperty("hologram").GetProperty("important").GetString());
    }

    [Fact]
    public void An_unknown_interactive_reply_keeps_its_subtype_and_body()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [{
              "from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
              "type": "interactive",
              "interactive": {"type": "carousel_reply", "carousel_reply": {"card": 2}}
            }]
            """));

        var message = Assert.IsType<UnknownMessage>(Assert.Single(events));

        Assert.Equal("interactive", message.Type);
        Assert.Equal("carousel_reply", message.InteractiveType);
        Assert.Contains("\"card\"", message.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void One_unreadable_message_does_not_cost_the_messages_beside_it()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [
              {"from": "79000000001", "id": "good-1", "type": "text", "text": {"body": "hello"}},
              {"from": "79000000001", "id": "bad", "type": "text", "text": {"body": 42}},
              {"from": "79000000001", "id": "good-2", "type": "text", "text": {"body": "again"}}
            ]
            """));

        Assert.Equal(3, events.Count);

        // In order, with the good ones typed and the bad one reported on its own — carrying
        // its own body rather than the whole delivery, and the number it arrived on.
        Assert.Equal("hello", Assert.IsType<TextMessage>(events[0]).Text);
        var unreadable = Assert.IsType<UnknownEvent>(events[1]);
        Assert.Equal("messages", unreadable.Field);
        Assert.Equal("106540352242922", unreadable.PhoneNumberId);
        Assert.Contains("\"bad\"", unreadable.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("good-1", unreadable.Json, StringComparison.Ordinal);
        Assert.Equal("again", Assert.IsType<TextMessage>(events[2]).Text);
    }

    [Fact]
    public void One_unreadable_status_does_not_cost_the_statuses_beside_it()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "statuses": [
              {"id": "wamid.A", "status": "delivered", "timestamp": "1755000000", "recipient_id": "79000000001"},
              {"id": "wamid.B", "status": "read", "timestamp": "1755000000", "recipient_id": "79000000001",
               "conversation": "not-an-object"},
              {"id": "wamid.C", "status": "sent", "timestamp": "1755000000", "recipient_id": "79000000001"}
            ]
            """));

        Assert.Equal(3, events.Count);
        Assert.Equal(MessageDeliveryStatus.Delivered, Assert.IsType<MessageStatusChanged>(events[0]).Status);
        Assert.Contains("wamid.B", Assert.IsType<UnknownEvent>(events[1]).Json, StringComparison.Ordinal);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.IsType<MessageStatusChanged>(events[2]).Status);
    }

    [Fact]
    public void An_out_of_band_error_is_parsed()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery($$"""
            "errors": [{"code": {{WhatsAppErrorCodes.MessageThroughputReached}}, "message": "Rate limit hit"}]
            """));

        Assert.Equal(
            WhatsAppErrorCodes.MessageThroughputReached,
            Assert.IsType<WebhookError>(Assert.Single(events)).Error.Code);
    }

    [Fact]
    public void One_delivery_can_carry_several_events()
    {
        var events = WhatsAppWebhookParser.Parse(Delivery("""
            "messages": [
              {"from": "79000000001", "id": "wamid.A", "timestamp": "1755000000",
               "type": "text", "text": {"body": "one"}},
              {"from": "79000000002", "id": "wamid.B", "timestamp": "1755000001",
               "type": "text", "text": {"body": "two"}}
            ],
            "statuses": [{"id": "wamid.OURS", "status": "read", "timestamp": "1755000002",
                          "recipient_id": "79000000003"}]
            """));

        Assert.Equal(3, events.Count);
        Assert.Equal(2, events.OfType<TextMessage>().Count());
        Assert.Single(events.OfType<MessageStatusChanged>());
    }

    [Fact]
    public void A_change_without_a_phone_number_is_reported_rather_than_dropped()
    {
        // Nothing else in the payload identifies the number, so the message cannot be
        // attributed to a tenant and must not be handed to a handler as though it could. It
        // must not vanish either: an incoming message disappearing is not something an
        // application can find out about any other way.
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[{"id":"W","changes":[{"field":"messages",
             "value":{"messaging_product":"whatsapp",
              "messages":[{"from":"79000000001","id":"wamid.A","timestamp":"1","type":"text",
                           "text":{"body":"hi"}}]}}]}]}
            """);

        var unknown = Assert.IsType<UnknownEvent>(Assert.Single(events));

        Assert.Equal("messages", unknown.Field);
        Assert.Contains("wamid.A", unknown.Json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void A_body_that_is_not_a_delivery_is_reported(string body)
    {
        Assert.Throws<WhatsAppException>(() => WhatsAppWebhookParser.Parse(body));
    }

    [Fact]
    public void Valid_json_shaped_wrong_is_reported_rather_than_thrown_raw()
    {
        // A null where an entry belongs. Anything but a WhatsAppException escapes the endpoint
        // as a 500, bypassing the unparsed-webhook handler and setting Meta redelivering for a
        // week.
        Assert.Throws<WhatsAppException>(() => WhatsAppWebhookParser.Parse("""{"entry":[null]}"""));
    }

    [Fact]
    public void An_item_that_binds_but_cannot_be_converted_costs_that_item_alone()
    {
        // Both nulls sit inside something that bound, so nothing objects until it is read.
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[{"id":"W","time":1755000000,"changes":[
             {"field":"messages","value":{"messaging_product":"whatsapp","metadata":{"phone_number_id":"P"},
              "statuses":[
               {"id":"wamid.A","status":"failed","timestamp":"1755000000","recipient_id":"79000000001","errors":[null]},
               {"id":"wamid.B","status":"sent","timestamp":"1755000000","recipient_id":"79000000001"}],
              "errors":[null]}},
             {"field":"template_category_update","value":{"message_template_id":1,"new_category":"MARKETING"}}]}]}
            """);

        Assert.Collection(
            events,
            e => Assert.Contains("wamid.A", Assert.IsType<UnknownEvent>(e).Json, StringComparison.Ordinal),
            e => Assert.Equal("wamid.B", Assert.IsType<MessageStatusChanged>(e).MessageId),
            e => Assert.Equal("messages", Assert.IsType<UnknownEvent>(e).Field),
            e => Assert.IsType<TemplateCategoryChanged>(e));
    }

    [Fact]
    public void A_timestamp_out_of_range_costs_neither_its_message_nor_the_ones_beside_it()
    {
        // Milliseconds where seconds belong: a valid long, past DateTimeOffset's range.
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[
             {"id":"W","time":1755000000,"changes":[{"field":"messages",
              "value":{"messaging_product":"whatsapp","metadata":{"phone_number_id":"P"},
               "messages":[
                {"from":"79000000001","id":"wamid.A","timestamp":"1755000000000","type":"text","text":{"body":"a"}},
                {"from":"79000000001","id":"wamid.B","timestamp":"1755000001","type":"text","text":{"body":"b"}}]}}]},
             {"id":"W","time":1755000000000,"changes":[{"field":"template_category_update",
              "value":{"message_template_id":1,"new_category":"MARKETING",
                       "category_update_timestamp":1755000000000}}]}]}
            """);

        Assert.Equal(3, events.Count);
        // The entry's own time stands in for the one that could not be read.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1755000000), Assert.IsType<TextMessage>(events[0]).Timestamp);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1755000001), Assert.IsType<TextMessage>(events[1]).Timestamp);
        Assert.Null(Assert.IsType<TemplateCategoryChanged>(events[2]).ChangesAt);
    }

    [Fact]
    public void A_null_reaction_emoji_reads_as_a_removed_reaction()
    {
        var events = WhatsAppWebhookParser.Parse("""
            {"object":"whatsapp_business_account","entry":[{"id":"W","changes":[{"field":"messages",
             "value":{"messaging_product":"whatsapp",
              "metadata":{"display_phone_number":"15550001111","phone_number_id":"P"},
              "messages":[{"from":"79000000001","id":"wamid.R","timestamp":"1755000000","type":"reaction",
                           "reaction":{"message_id":"wamid.A","emoji":null}}]}}]}]}
            """);

        Assert.True(Assert.IsType<ReactionMessage>(Assert.Single(events)).IsRemoved);
    }
}
