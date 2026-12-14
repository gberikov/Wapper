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
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddWhatsApp();
        builder.Services.AddWhatsAppWebhooks();
        builder.Services.AddSingleton<IWhatsAppCredentialsProvider, Database>();
        builder.Services.AddSingleton<IWhatsAppWebhookTenantResolver, Database>();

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
        public ValueTask<WhatsAppCredentials> GetCredentialsAsync(string tenant, CancellationToken cancellationToken = default) =>
            tenant == "acme"
                ? ValueTask.FromResult(new WhatsAppCredentials { AccessToken = "token", PhoneNumberId = Number, AppSecret = Secret })
                : throw new WhatsAppConfigurationException($"No tenant '{tenant}'.");

        public ValueTask<string?> ResolveAsync(WhatsAppWebhookOrigin origin, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(origin.PhoneNumberId == Number ? "acme" : null);
    }
}
