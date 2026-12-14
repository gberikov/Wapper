using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wapper.AspNetCore;
using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// What one event's failure is allowed to cost the rest: nothing but the delivery's status.
/// </summary>
public class WebhookDispatchIsolationTests
{
    private const string AppSecret = "app-secret";

    /// <summary>Two messages in one delivery, the way Meta batches them.</summary>
    private const string TwoMessages = """
        {"object":"whatsapp_business_account","entry":[{"id":"W","changes":[{"field":"messages",
         "value":{"messaging_product":"whatsapp",
          "metadata":{"display_phone_number":"15550001111","phone_number_id":"P"},
          "messages":[
            {"from":"79000000001","id":"wamid.A","timestamp":"1755000000","type":"text","text":{"body":"boom"}},
            {"from":"79000000001","id":"wamid.B","timestamp":"1755000000","type":"text","text":{"body":"fine"}}]}}]}]}
        """;

    [Fact]
    public async Task Each_event_gets_a_scope_of_its_own()
    {
        var (response, seen) = await PostAsync();

        // The scoped "database context" the two events saw: one per event, so the one left
        // dirty by the failure on the first is not the one the second saves through.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(2, seen.ContextsByMessage.Count);
        Assert.NotEqual(seen.ContextsByMessage["wamid.A"], seen.ContextsByMessage["wamid.B"]);
    }

    [Fact]
    public async Task A_throwing_handler_does_not_keep_the_others_from_the_event()
    {
        var (_, seen) = await PostAsync();

        // The catch-all saw the event whose TextMessage handler threw, as well as the other.
        Assert.Equal(["wamid.A", "wamid.B"], seen.CaughtAll);
    }

    private static async Task<(HttpResponseMessage Response, Seen Seen)> PostAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        var seen = new Seen();
        builder.Services.AddSingleton(seen);
        builder.Services.AddScoped<FakeDbContext>();
        builder.Services.AddWhatsApp(options => options.AppSecret = AppSecret);
        builder.Services.AddWhatsAppWebhookHandler<SavingHandler, TextMessage>();
        builder.Services.AddWhatsAppWebhookHandler<CatchAllHandler, WhatsAppEvent>();

        await using var app = builder.Build();
        app.MapWhatsAppWebhook("/whatsapp");
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/whatsapp")
        {
            Content = new StringContent(TwoMessages, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(
            WhatsAppWebhookSignature.HeaderName,
            "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(AppSecret),
                Encoding.UTF8.GetBytes(TwoMessages))).ToLowerInvariant());

        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        return (response, seen);
    }

    private sealed class Seen
    {
        public Dictionary<string, FakeDbContext> ContextsByMessage { get; } = [];

        public List<string> CaughtAll { get; } = [];
    }

    private sealed class FakeDbContext;

    private sealed class SavingHandler(FakeDbContext db, Seen seen) : IWhatsAppEventHandler<TextMessage>
    {
        public Task HandleAsync(TextMessage message, CancellationToken cancellationToken = default)
        {
            seen.ContextsByMessage[message.Id] = db;

            return message.Text == "boom"
                ? throw new InvalidOperationException("SaveChanges failed.")
                : Task.CompletedTask;
        }
    }

    private sealed class CatchAllHandler(Seen seen) : IWhatsAppEventHandler<WhatsAppEvent>
    {
        public Task HandleAsync(WhatsAppEvent notification, CancellationToken cancellationToken = default)
        {
            seen.CaughtAll.Add(((TextMessage)notification).Id);
            return Task.CompletedTask;
        }
    }
}
