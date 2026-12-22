using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wapper.AspNetCore;
using Wapper.Webhooks;

namespace Wapper.Tests.Webhooks;

/// <summary>
/// One phone number on two Messaging accounts, each a tenant on a Meta app of its own. The
/// number no longer says whose secret a delivery was signed with; the account beside it does.
/// </summary>
public class SharedNumberWebhookTests
{
    private const string Number = "106540352242922";
    private const string OtherNumber = "115540352242911";

    [Theory]
    [InlineData("acme-account", "acme-secret", HttpStatusCode.OK)]
    [InlineData("globex-account", "globex-secret", HttpStatusCode.OK)]
    [InlineData("acme-account", "globex-secret", HttpStatusCode.Forbidden)]
    [InlineData("globex-account", "acme-secret", HttpStatusCode.Forbidden)]
    public async Task Each_tenant_on_a_shared_number_verifies_its_own_deliveries(
        string account,
        string secret,
        HttpStatusCode expected)
    {
        var status = await PostAsync(
            services =>
            {
                Tenant(services, "acme", Number, "acme-secret", o => o.WhatsAppBusinessAccountId = "acme-account");
                Tenant(services, "globex", Number, "globex-secret", o => o.MessagingAccountId = "globex-account");
            },
            Number,
            account,
            secret);

        Assert.Equal(expected, status);
    }

    [Fact]
    public async Task Going_by_the_account_alone_does_not_let_a_tenant_sign_for_another_s_number()
    {
        // A resolver of the host's own that looks at the account first. Globex signs with its
        // own secret, under its own account, a message on a number only acme has.
        var status = await PostAsync(
            services =>
            {
                Tenant(services, "acme", Number, "acme-secret", _ => { });
                Tenant(services, "globex", OtherNumber, "globex-secret", _ => { });
                services.AddSingleton<IWhatsAppWebhookTenantResolver, AccountFirst>();
            },
            Number,
            "globex-account",
            "globex-secret");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Theory]
    // The setting that names the messaging account outweighs the older one.
    [InlineData(Number, "B", "messaging")]
    [InlineData(null, "B", "messaging")]
    [InlineData(Number, "A", "business")]
    // Nobody has this account: the tenant that never named one is the better guess.
    [InlineData(Number, "C", "silent")]
    // One tenant on the number, with the wrong account configured. It keeps receiving.
    [InlineData(OtherNumber, "C", "alone")]
    // The number outweighs the account.
    [InlineData(OtherNumber, "A", "alone")]
    [InlineData("999", "C", null)]
    public async Task The_best_fit_is_chosen(string? number, string account, string? expected)
    {
        var services = new ServiceCollection();
        services.AddWhatsAppWebhooks();
        Tenant(services, "business", Number, "s", o => o.WhatsAppBusinessAccountId = "A");
        Tenant(services, "older", Number, "s", o => o.WhatsAppBusinessAccountId = "B");
        Tenant(services, "messaging", Number, "s", o => o.MessagingAccountId = "B");
        Tenant(services, "silent", Number, "s", _ => { });
        Tenant(services, "alone", OtherNumber, "s", o => o.WhatsAppBusinessAccountId = "wrong");

        await using var provider = services.BuildServiceProvider();

        Assert.Equal(
            expected,
            await provider.GetRequiredService<IWhatsAppWebhookTenantResolver>()
                .ResolveAsync(new(number, account), TestContext.Current.CancellationToken));
    }

    private static void Tenant(
        IServiceCollection services,
        string name,
        string number,
        string secret,
        Action<WhatsAppOptions> account) =>
        services.AddWhatsApp(name, options =>
        {
            options.AccessToken = "token";
            options.PhoneNumberId = number;
            options.AppSecret = secret;
            account(options);
        });

    private static async Task<HttpStatusCode> PostAsync(
        Action<IServiceCollection> tenants,
        string number,
        string account,
        string secret)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddWhatsAppWebhooks();
        tenants(builder.Services);

        await using var app = builder.Build();
        app.MapWhatsAppWebhookForTenants("/whatsapp");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var body = $$$"""
            {"object":"whatsapp_business_account","entry":[{"id":"{{{account}}}","changes":[{"field":"messages",
             "value":{"messaging_product":"whatsapp","metadata":{"phone_number_id":"{{{number}}}"},
              "messages":[{"from":"79000000001","id":"wamid.A","timestamp":"1755000000",
                           "type":"text","text":{"body":"hello"}}]}}]}]}
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/whatsapp")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(
            WhatsAppWebhookSignature.HeaderName,
            "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(secret),
                Encoding.UTF8.GetBytes(body))));

        return (await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    private sealed class AccountFirst : IWhatsAppWebhookTenantResolver
    {
        public ValueTask<string?> ResolveAsync(
            WhatsAppWebhookOrigin origin,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(
                origin.BusinessAccountId == "globex-account" ? "globex"
                : origin.PhoneNumberId == Number ? "acme"
                : null);
    }
}
