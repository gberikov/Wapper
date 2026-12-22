using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wapper.AspNetCore;
using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// A host whose tenants live in a database, each on its own Meta app: nothing about them is in
/// configuration, so the app secret has to come from the credentials provider.
/// </summary>
public class DatabaseTenantSecretTests
{
    private const string Number = "106540352242922";
    private const string Secret = "acme-app-secret";

    private const string Body = """
        {"object":"whatsapp_business_account","entry":[{"id":"W","changes":[{"field":"messages",
         "value":{"messaging_product":"whatsapp",
          "metadata":{"display_phone_number":"15550001111","phone_number_id":"106540352242922"},
          "messages":[{"from":"79000000001","id":"wamid.A","timestamp":"1755000000",
                       "type":"text","text":{"body":"hello"}}]}}]}]}
        """;

    [Theory]
    [InlineData(Secret, HttpStatusCode.OK)]
    [InlineData("somebody-else-s-secret", HttpStatusCode.Forbidden)]
    public async Task The_secret_comes_from_the_credentials_provider_when_configuration_has_none(
        string signedWith,
        HttpStatusCode expected)
    {
        var database = new Database();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddWhatsApp();
        builder.Services.AddWhatsAppWebhooks();
        builder.Services.AddSingleton<IWhatsAppCredentialsProvider>(database);
        builder.Services.AddSingleton<IWhatsAppWebhookTenantResolver>(database);

        await using var app = builder.Build();
        app.MapWhatsAppWebhookForTenants("/whatsapp");
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/whatsapp")
        {
            Content = new StringContent(Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(WhatsAppWebhookSignature.HeaderName, Sign(Body, signedWith));

        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        // Each read is a query, and the checks after the signature need the same row.
        Assert.Equal(1, database.SecretsRead);
    }

    [Theory]
    // The same entry over and over: one lookup of each kind.
    [InlineData(false, 1)]
    // One number under a different account each time. Every origin has to be resolved, but
    // they are all one tenant, whose secret is read once.
    [InlineData(true, 64)]
    public async Task An_unsigned_body_repeating_itself_does_not_repeat_the_lookups(bool varyAccount, int resolved)
    {
        var database = new Database();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddWhatsApp();
        builder.Services.AddWhatsAppWebhooks();
        builder.Services.AddSingleton<IWhatsAppCredentialsProvider>(database);
        builder.Services.AddSingleton<IWhatsAppWebhookTenantResolver>(database);

        await using var app = builder.Build();
        app.MapWhatsAppWebhookForTenants("/whatsapp");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var entries = Enumerable.Range(0, 64).Select(i =>
            "{\"id\":\"W" + (varyAccount ? i : 0) + "\",\"changes\":[{\"value\":{\"metadata\":" +
            "{\"phone_number_id\":\"" + Number + "\"}}}]}");
        using var content = new StringContent("{\"entry\":[" + string.Join(',', entries) + "]}");

        var response = await app.GetTestClient()
            .PostAsync("/whatsapp", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(resolved, database.Resolved);
        Assert.Equal(1, database.SecretsRead);
    }

    [Fact]
    public void The_app_secret_is_never_printed()
    {
        var credentials = new WhatsAppCredentials { AccessToken = "t", PhoneNumberId = "p", AppSecret = Secret };

        Assert.DoesNotContain(Secret, credentials.ToString(), StringComparison.Ordinal);
    }

    private static string Sign(string body, string secret) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private sealed class Database : IWhatsAppCredentialsProvider, IWhatsAppWebhookTenantResolver
    {
        public int Resolved { get; private set; }

        public int SecretsRead { get; private set; }

        public ValueTask<WhatsAppCredentials> GetCredentialsAsync(string tenant, CancellationToken cancellationToken = default)
        {
            SecretsRead++;

            return tenant == "acme"
                ? ValueTask.FromResult(new WhatsAppCredentials { AccessToken = "token", PhoneNumberId = Number, AppSecret = Secret })
                : throw new WhatsAppConfigurationException($"No tenant '{tenant}'.");
        }

        public ValueTask<string?> ResolveAsync(WhatsAppWebhookOrigin origin, CancellationToken cancellationToken = default)
        {
            Resolved++;

            return ValueTask.FromResult(origin.PhoneNumberId == Number ? "acme" : null);
        }
    }
}
