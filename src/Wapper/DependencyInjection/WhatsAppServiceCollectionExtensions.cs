using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Wapper;
using Wapper.Internal;
using Wapper.RateLimiting;
using Wapper.Webhooks;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the WhatsApp Cloud API client.</summary>
public static class WhatsAppServiceCollectionExtensions
{
    /// <summary>Name of the <see cref="HttpClient"/> the client sends through.</summary>
    public const string HttpClientName = "Wapper";

    /// <summary>
    /// Registers the client against the <c>WhatsApp</c> configuration section.
    /// </summary>
    /// <param name="services">The container.</param>
    /// <param name="configure">
    /// Optional. Runs after the section is bound, so what it sets wins — which is how a value
    /// is pinned in code while the rest still comes from configuration.
    /// </param>
    /// <returns>
    /// The <see cref="IHttpClientBuilder"/> of the underlying client, so handlers and
    /// policies can be chained onto it.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The section is found by name, so nothing has to be passed in:
    /// <c>services.AddWhatsApp()</c> is the whole registration for an application with one
    /// phone number and an <c>appsettings.json</c>. Entries under
    /// <see cref="WhatsAppOptions.TenantsSectionName"/> work too, and are bound the first
    /// time a tenant is asked for.
    /// </para>
    /// <para>
    /// Configuration is optional here rather than required: with none registered this
    /// configures nothing and leaves the defaults, so
    /// <c>services.AddWhatsApp(o => { … })</c> is a complete registration on its own.
    /// </para>
    /// <para>
    /// Two things the overload taking a section does that this one cannot: it fails startup
    /// for a tenant whose settings are invalid rather than waiting for its first call, and it
    /// picks up a configuration reload. Both need the tenants enumerated, which needs the
    /// section.
    /// </para>
    /// </remarks>
    public static IHttpClientBuilder AddWhatsApp(
        this IServiceCollection services,
        Action<WhatsAppOptions>? configure = null) =>
        services.AddWhatsApp(WhatsAppTenant.Default, configure);

    /// <summary>
    /// Registers every tenant the configuration section describes.
    /// </summary>
    /// <param name="services">The container.</param>
    /// <param name="configuration">
    /// The <c>WhatsApp</c> section. What it sets directly configures the default tenant; a
    /// <see cref="WhatsAppOptions.TenantsSectionName"/> child registers one named tenant per
    /// entry, keyed by the name <c>IWhatsAppClient.For(tenant)</c> takes.
    /// </param>
    /// <param name="configure">
    /// Runs for every tenant registered here, after the configuration is bound, so it wins
    /// over both. For settings that differ per tenant, put them in that tenant's section.
    /// </param>
    /// <remarks>
    /// <para>
    /// An application with one business phone number writes its settings in the section and
    /// stops; there is nothing else to do and no tenant to name. One with several adds a
    /// <c>Tenants</c> entry each, and every entry inherits what is set alongside it — so the
    /// app secret, the Graph API version and the rate limits are written once and only the
    /// credentials are repeated.
    /// </para>
    /// <para>
    /// The default tenant is registered either way. In a multi-tenant host that is what the
    /// webhook endpoint reads its <see cref="WhatsAppOptions.AppSecret"/> and
    /// <see cref="WhatsAppOptions.WebhookVerifyToken"/> from, and it deliberately has no
    /// credentials of its own: sending through it then fails saying so, rather than sending
    /// as whichever tenant happened to be first.
    /// </para>
    /// </remarks>
    public static IHttpClientBuilder AddWhatsApp(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<WhatsAppOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        Register(services, WhatsAppTenant.Default, shared: null, own: configuration, configure);

        foreach (var tenant in configuration.GetSection(WhatsAppOptions.TenantsSectionName).GetChildren())
        {
            // Bound twice: the shared section first, then the tenant's own over the top of
            // it. Without that a version or a limit set for everybody would silently apply to
            // the default tenant alone, which is the one nobody sends through.
            Register(services, tenant.Key, shared: configuration, own: tenant, configure);
        }

        return services.AddWhatsAppCore();
    }

    /// <summary>
    /// Registers a named tenant against the <c>WhatsApp</c> configuration section.
    /// </summary>
    /// <param name="services">The container.</param>
    /// <param name="tenant">
    /// Tenant name, passed later to <c>IWhatsAppClient.For(tenant)</c>. Use
    /// <see cref="WhatsAppTenant.Default"/> for an application with a single phone number.
    /// </param>
    /// <param name="configure">
    /// Optional. Runs after the section is bound, so what it sets wins.
    /// </param>
    /// <remarks>
    /// The tenant reads the section itself and then its own entry under
    /// <see cref="WhatsAppOptions.TenantsSectionName"/>, so it inherits everything shared.
    /// </remarks>
    public static IHttpClientBuilder AddWhatsApp(
        this IServiceCollection services,
        string tenant,
        Action<WhatsAppOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenant);

        // Before the delegate, so the delegate still wins. Registration order is the order
        // the options are configured in.
        services.AddWhatsAppConventionBinding();

        Register(services, tenant, shared: null, own: null, configure);

        return services.AddWhatsAppCore();
    }

    /// <summary>
    /// Teaches the container to bind any tenant from the conventional section.
    /// </summary>
    /// <remarks>
    /// Registered once however many tenants are added, and only by the overloads that were
    /// given no section of their own — an explicit section is an instruction to read that and
    /// nothing else.
    /// </remarks>
    /// <remarks>
    /// The implementation type is named as well as the service type, because that is what
    /// <c>TryAddEnumerable</c> compares against: a factory alone is indistinguishable from
    /// every other way of configuring these options, and it refuses rather than guesses.
    /// </remarks>
    private static void AddWhatsAppConventionBinding(this IServiceCollection services) =>
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IConfigureOptions<WhatsAppOptions>, WhatsAppConventionBinder>(
                static provider => new WhatsAppConventionBinder(provider.GetService<IConfiguration>())));

    /// <summary>
    /// Registers one named tenant from one configuration section.
    /// </summary>
    /// <remarks>
    /// The section is the tenant's own, and nothing is inherited from around it. Use the
    /// overload without a name to read a whole <c>WhatsApp</c> section, tenants and all.
    /// </remarks>
    public static IHttpClientBuilder AddWhatsApp(
        this IServiceCollection services,
        string tenant,
        IConfiguration configuration,
        Action<WhatsAppOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(configuration);

        Register(services, tenant, shared: null, own: configuration, configure);

        return services.AddWhatsAppCore();
    }

    /// <summary>
    /// Binds one tenant's options: the shared section, then its own, then the code.
    /// </summary>
    /// <remarks>
    /// Order is the whole point. Configuration binding leaves alone what a source does not
    /// set, so each layer overrides only what it mentions.
    /// </remarks>
    private static void Register(
        IServiceCollection services,
        string tenant,
        IConfiguration? shared,
        IConfiguration? own,
        Action<WhatsAppOptions>? configure)
    {
        services.TenantNames().Add(tenant);

        var options = services.AddOptions<WhatsAppOptions>(tenant);

        if (shared is not null)
        {
            options.Bind(shared);
        }

        if (own is not null)
        {
            options.Bind(own);
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.ValidateOnStart();
    }

    /// <summary>
    /// The list of registered tenant names, created on the first registration and shared by
    /// every one after it.
    /// </summary>
    /// <remarks>
    /// Held as an instance rather than resolved, because it is written while the container is
    /// being built and read only once it is running. <c>IOptionsMonitor</c> cannot be asked
    /// which names exist, and resolving a webhook delivery to a tenant has to look at all of
    /// them.
    /// </remarks>
    private static WhatsAppTenantNames TenantNames(this IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(WhatsAppTenantNames)
                && descriptor.ImplementationInstance is WhatsAppTenantNames existing)
            {
                return existing;
            }
        }

        var names = new WhatsAppTenantNames();

        services.AddSingleton(names);

        return names;
    }

    private static IHttpClientBuilder AddWhatsAppCore(this IServiceCollection services)
    {
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<WhatsAppOptions>, WhatsAppOptionsValidator>());

        // Replaced by the host when credentials come from somewhere other than configuration.
        services.TryAddSingleton<IWhatsAppCredentialsProvider>(static provider =>
            new OptionsCredentialsProvider(
                provider.GetRequiredService<IOptionsMonitor<WhatsAppOptions>>(),
                provider.GetRequiredService<WhatsAppTenantNames>(),
                provider.GetService<IConfiguration>()));

        // Replaced for the same reason: a host whose tenants live in a database knows which
        // one a delivery belongs to, and walking the configured options cannot. The
        // configuration is resolved rather than required, because a service collection
        // without one is a perfectly good way to use this library from a test.
        services.TryAddSingleton<IWhatsAppWebhookTenantResolver>(static provider =>
            new OptionsWebhookTenantResolver(
                provider.GetRequiredService<IOptionsMonitor<WhatsAppOptions>>(),
                provider.GetRequiredService<WhatsAppTenantNames>(),
                provider.GetService<IConfiguration>()));

        // Replaced by the Redis package when the application runs in more than one instance.
        services.TryAddSingleton<IWhatsAppRateLimiter, InMemoryRateLimiter>();

        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton<IWhatsAppClient, WhatsAppClient>();

        // Resolvable on their own, for code that only ever touches one resource group and
        // should not have to know the facade exists.
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Messages);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Media);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Templates);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().PhoneNumbers);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Account);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().BusinessProfile);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Flows);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Analytics);
        services.TryAddSingleton(static provider => provider.GetRequiredService<IWhatsAppClient>().Raw);

        return services
            .AddHttpClient<GraphApiClient>(HttpClientName)
            .ConfigureHttpClient(static client =>
            {
                // Every tenant sets its own timeout, enforced per call. A timeout on the
                // shared client would cap them all at whichever tenant was registered first.
                client.Timeout = Timeout.InfiniteTimeSpan;

                // Graph speaks HTTP/2, and a number sending a thousand messages a second is
                // better off multiplexing them over a few connections than opening one per
                // request. Negotiated, not demanded: a proxy that only speaks 1.1 still works.
                client.DefaultRequestVersion = HttpVersion.Version20;
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            })
            // IWhatsAppClient is a singleton and holds this client for the life of the
            // process, so the factory never gets to hand it a rebuilt handler. Rotating the
            // connections inside the handler instead is what keeps a DNS change to
            // graph.facebook.com from being ignored until the next deployment.
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            // Says out loud what is already true: the handler is never rotated, because
            // nothing ever asks the factory for a second one.
            // No RedactLoggedHeaders: since 9.0 the factory's logging redacts every header
            // value and the query string by default, which covers the bearer token and the
            // one-time code PhoneNumbers.VerifyAsync puts in the query. Naming headers here
            // would narrow that to the ones named.
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
    }
}
