using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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

    [Theory]
    [InlineData("acme-account", "acme-secret")]
    [InlineData("globex-account", "globex-secret")]
    public async Task A_shared_number_needs_no_access_token_to_receive(string account, string secret)
    {
        var status = await PostAsync(
            services =>
            {
                Tenant(services, "acme", Number, "acme-secret", o => o.WhatsAppBusinessAccountId = "acme-account");
                Tenant(services, "globex", Number, "globex-secret", o => o.WhatsAppBusinessAccountId = "globex-account");
                services.PostConfigureAll<WhatsAppOptions>(o => o.AccessToken = null);
            },
            Number,
            account,
            secret);

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Theory]
    [InlineData(Number, HttpStatusCode.OK)]
    // Still somebody else's number.
    [InlineData(OtherNumber, HttpStatusCode.Forbidden)]
    public async Task A_host_that_only_receives_registers_no_credentials_provider(string number, HttpStatusCode expected)
    {
        var status = await PostAsync(
            services =>
            {
                services.Configure<WhatsAppOptions>("acme", o => o.AppSecret = "acme-secret");
                services.Configure<WhatsAppOptions>("globex", o => o.AppSecret = "globex-secret");
                services.AddSingleton<IWhatsAppWebhookTenantResolver, AccountFirst>();
            },
            number,
            number == Number ? "acme-account" : "globex-account",
            "acme-secret");

        Assert.Equal(expected, status);
    }

    [Theory]
    // Broken tenants on either side of the one the delivery is for.
    [InlineData("a")]
    [InlineData("z")]
    public async Task One_tenant_s_broken_settings_do_not_stop_another_s_deliveries(string broken)
    {
        await using var provider = WithBrokenTenant(broken);
        var resolver = provider.GetRequiredService<IWhatsAppWebhookTenantResolver>();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("b", await resolver.ResolveAsync(new(Number, "b-account"), ct));
        Assert.Equal("b", await resolver.ResolveAsync(new(Number, string.Empty), ct));
        Assert.Equal("b", await resolver.ResolveAsync(new(null, "b-account"), ct));
    }

    [Theory]
    [InlineData(OtherNumber, "")]
    [InlineData(null, "broken-account")]
    // Naming one's own account beside the number does not make up for it.
    [InlineData(OtherNumber, "b-account")]
    public async Task What_may_be_a_broken_tenant_s_is_not_called_nobody_s(string? number, string account)
    {
        // Answering null would let an event for the broken tenant through on b's signature.
        await using var provider = WithBrokenTenant("z");

        await Assert.ThrowsAsync<OptionsValidationException>(async () =>
            await provider.GetRequiredService<IWhatsAppWebhookTenantResolver>()
                .ResolveAsync(new(number, account), TestContext.Current.CancellationToken));
    }

    private static ServiceProvider WithBrokenTenant(string broken)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["WhatsApp:Tenants:b:PhoneNumberId"] = Number,
                ["WhatsApp:Tenants:b:WhatsAppBusinessAccountId"] = "b-account",
                [$"WhatsApp:Tenants:{broken}:PhoneNumberId"] = OtherNumber,
                [$"WhatsApp:Tenants:{broken}:WhatsAppBusinessAccountId"] = "broken-account",
                [$"WhatsApp:Tenants:{broken}:GraphApiVersion"] = "latest",
            })
            .Build());
        services.AddWhatsApp();
        services.AddWhatsAppWebhooks();

        return services.BuildServiceProvider();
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
