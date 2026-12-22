using System.Buffers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wapper.Webhooks;

namespace Wapper.AspNetCore;

/// <summary>Maps the endpoint the Cloud API posts to.</summary>
public static class WhatsAppWebhookEndpointExtensions
{
    /// <summary>
    /// A webhook body is a handful of kilobytes. Reading an unbounded one from a public
    /// endpoint is an invitation, and the signature cannot be checked until the whole body
    /// has been read.
    /// </summary>
    private const int MaxBodyBytes = 1024 * 1024;

    /// <summary>
    /// Maps the webhook endpoint: the verification handshake on GET, and deliveries on POST.
    /// </summary>
    /// <param name="endpoints">The route builder.</param>
    /// <param name="pattern">Where to map it, for example <c>/whatsapp</c>.</param>
    /// <param name="tenant">
    /// Which tenant's app secret and verify token to check against. Every tenant on one Meta
    /// app shares an app secret, so one endpoint serves all of them; tenants on separate apps
    /// have separate secrets, and want either an endpoint each or
    /// <see cref="MapWhatsAppWebhookForTenants"/>.
    /// </param>
    /// <returns>The mapped endpoints, so authorization and metadata can be chained on.</returns>
    public static IEndpointConventionBuilder MapWhatsAppWebhook(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/whatsapp",
        string tenant = WhatsAppTenant.Default)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return Map(endpoints, pattern, tenant);
    }

    /// <summary>
    /// Maps one webhook endpoint for every tenant, checking each delivery against the app
    /// secret of the tenant it turns out to be for.
    /// </summary>
    /// <param name="endpoints">The route builder.</param>
    /// <param name="pattern">Where to map it, for example <c>/whatsapp</c>.</param>
    /// <returns>The mapped endpoints, so authorization and metadata can be chained on.</returns>
    /// <remarks>
    /// <para>
    /// For a host whose tenants are on more than one Meta app, and therefore have more than
    /// one app secret. <see cref="MapWhatsAppWebhook"/> checks every delivery against one
    /// tenant's secret, which is correct and enough when they share an app.
    /// </para>
    /// <para>
    /// Which tenant a delivery is for comes from
    /// <see cref="IWhatsAppWebhookTenantResolver"/>, whose default implementation matches the
    /// numbers and accounts in configuration. A host keeping its tenants in a database
    /// registers its own.
    /// </para>
    /// <para>
    /// The subscription handshake is checked against the default tenant's
    /// <see cref="WhatsAppOptions.WebhookVerifyToken"/>: a <c>GET</c> names no number, so
    /// there is nothing to resolve by. The verify token is a value you choose rather than one
    /// Meta issues, so one shared across tenants costs nothing.
    /// </para>
    /// </remarks>
    public static IEndpointConventionBuilder MapWhatsAppWebhookForTenants(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/whatsapp")
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return Map(endpoints, pattern, tenant: null);
    }

    /// <summary>
    /// Maps the two routes. A <paramref name="tenant"/> of <see langword="null"/> is the
    /// mode that resolves one per delivery.
    /// </summary>
    private static IEndpointConventionBuilder Map(
        IEndpointRouteBuilder endpoints,
        string pattern,
        string? tenant)
    {
        var group = endpoints.MapGroup(pattern);

        // Mapped as RequestDelegate rather than as a minimal-API lambda on purpose: the
        // lambda overloads bind parameters by reflection, which the trimming and AOT
        // analysers rightly refuse in a library that claims to be compatible with both.
        group.MapGet("/", (RequestDelegate)(context =>
            Verify(context, tenant ?? WhatsAppTenant.Default).ExecuteAsync(context)));

        group.MapPost("/", (RequestDelegate)(async context =>
            await (await ReceiveAsync(context, tenant).ConfigureAwait(false))
                .ExecuteAsync(context)
                .ConfigureAwait(false)));

        return group;
    }

    private static IResult Verify(HttpContext context, string tenant)
    {
        var options = context.RequestServices
            .GetRequiredService<IOptionsMonitor<WhatsAppOptions>>()
            .Get(tenant);

        if (string.IsNullOrWhiteSpace(options.WebhookVerifyToken))
        {
            Logger(context).LogError(
                "A webhook verification arrived for tenant '{Tenant}' but no WebhookVerifyToken " +
                "is configured, so the subscription cannot be confirmed.",
                tenant);

            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        var query = context.Request.Query;

        if (query["hub.mode"] != "subscribe"
            || !WhatsAppWebhookSignature.IsVerifyTokenValid(query["hub.verify_token"], options.WebhookVerifyToken))
        {
            // A plain status rather than Results.Forbid(): that one runs the authentication
            // stack, which a webhook endpoint has no reason to have configured.
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        // Meta wants the challenge echoed back as bare text. Anything else, including a JSON
        // string, fails the subscription.
        return Results.Text(query["hub.challenge"].ToString());
    }

    private static async Task<IResult> ReceiveAsync(HttpContext context, string? tenant)
    {
        var logger = Logger(context);

        // Read before the tenant is known, because in the resolving mode the body is the only
        // thing that says which tenant it is. Bounded, so an unverified body still cannot
        // cost more than a megabyte.
        var body = await ReadBodyAsync(context).ConfigureAwait(false);
        if (body is null)
        {
            logger.LogWarning("A webhook delivery was larger than {MaxBytes} bytes.", MaxBodyBytes);
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var secret = tenant is null
            ? await ResolveSecretAsync(context, body.WrittenMemory, logger).ConfigureAwait(false)
            : await SecretAsync(context, tenant, logger).ConfigureAwait(false);

        if (secret.Result is { } refusal)
        {
            return refusal;
        }

        var signature = context.Request.Headers[WhatsAppWebhookSignature.HeaderName].ToString();

        // Checked against the bytes as they arrived. Re-serializing a parsed model would
        // change whitespace or ordering and produce a different digest.
        if (!WhatsAppWebhookSignature.IsValid(body.WrittenSpan, signature, secret.AppSecret!))
        {
            logger.LogWarning(
                "A webhook delivery for tenant '{Tenant}' failed signature verification and " +
                "was rejected.",
                secret.Tenant);

            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        IReadOnlyList<WhatsAppEvent> events;

        try
        {
            events = WhatsAppWebhookParser.Parse(body.WrittenSpan);
        }
        catch (WhatsAppException exception)
        {
            return await KeepUnparsedAsync(context, body.WrittenMemory, secret.Tenant, exception, logger)
                .ConfigureAwait(false);
        }

        if (tenant is null
            && await NamesForeignTenantAsync(context, events, secret, logger).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return await DispatchAsync(context, events, logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether any parsed event names a tenant whose app secret is not the one the delivery
    /// was verified with.
    /// </summary>
    /// <remarks>
    /// The secret was picked by a forward scan of the unverified body, which cannot mirror the
    /// parser exactly. Without this check a tenant holding its own app secret could sign a
    /// body the scan routes to itself while the parser attributes an event to another tenant.
    /// An identifier that resolves to no tenant is let through: it belongs to nobody here,
    /// and a business portfolio on <c>MM_LITE_TERMS_SIGNED</c> is exactly that.
    /// A number can belong to several tenants, so an event is not foreign when its number and
    /// account together name one that has this number and the verified secret.
    /// </remarks>
    private static async Task<bool> NamesForeignTenantAsync(
        HttpContext context,
        IReadOnlyList<WhatsAppEvent> events,
        WebhookSecret verified,
        ILogger logger)
    {
        var resolver = context.RequestServices.GetRequiredService<IWhatsAppWebhookTenantResolver>();
        var checkedOrigins = new HashSet<WhatsAppWebhookOrigin>();
        var ownNumbers = new HashSet<WhatsAppWebhookOrigin>();

        foreach (var notification in events)
        {
            if ((!await IsOwnNumberAsync(new(notification.PhoneNumberId, notification.BusinessAccountId)).ConfigureAwait(false)
                    && await IsForeignAsync(new(notification.PhoneNumberId, string.Empty)).ConfigureAwait(false))
                || await IsForeignAsync(new(null, notification.BusinessAccountId)).ConfigureAwait(false)
                || (notification is AccountUpdated { EntryId: var entryId }
                    && await IsForeignAsync(new(null, entryId)).ConfigureAwait(false)))
            {
                return true;
            }
        }

        return false;

        async Task<bool> IsOwnNumberAsync(WhatsAppWebhookOrigin origin)
        {
            if (string.IsNullOrEmpty(origin.PhoneNumberId))
            {
                return false;
            }

            if (ownNumbers.Contains(origin))
            {
                return true;
            }

            var owner = await resolver.ResolveAsync(origin, context.RequestAborted).ConfigureAwait(false);

            // The tenant's own number is checked as well, because a custom resolver may go by
            // the account alone, and the account on the entry is whatever the signer wrote.
            var own = owner is not null
                && string.Equals(
                    (await SecretAsync(context, owner, logger).ConfigureAwait(false)).AppSecret,
                    verified.AppSecret,
                    StringComparison.Ordinal)
                && await HasNumberAsync(context, owner, origin.PhoneNumberId).ConfigureAwait(false);

            return own && ownNumbers.Add(origin);
        }

        async Task<bool> IsForeignAsync(WhatsAppWebhookOrigin origin)
        {
            if (string.IsNullOrEmpty(origin.PhoneNumberId) && string.IsNullOrEmpty(origin.BusinessAccountId))
            {
                return false;
            }

            if (!checkedOrigins.Add(origin))
            {
                return false;
            }

            var owner = await resolver.ResolveAsync(origin, context.RequestAborted).ConfigureAwait(false);

            if (owner is null || string.Equals(owner, verified.Tenant, StringComparison.Ordinal))
            {
                return false;
            }

            var secret = await SecretAsync(context, owner, logger).ConfigureAwait(false);

            if (string.Equals(secret.AppSecret, verified.AppSecret, StringComparison.Ordinal))
            {
                return false;
            }

            logger.LogWarning(
                "A webhook delivery verified for tenant '{Verified}' carried an event for tenant " +
                "'{Other}', which is on a different Meta app. It was rejected.",
                verified.Tenant,
                owner);

            return true;
        }
    }

    /// <summary>Whether a tenant is configured with this phone number.</summary>
    /// <remarks>
    /// A provider of the host's own is the authority on its tenants: the options of one kept
    /// in a database are the shared section's, whose number is the default tenant's. Otherwise
    /// the options are, and are read directly, because receiving needs no access token and the
    /// built-in provider gives no credentials without one.
    /// </remarks>
    private static async ValueTask<bool> HasNumberAsync(HttpContext context, string tenant, string phoneNumberId)
    {
        var number = context.RequestServices.GetService<IWhatsAppCredentialsProvider>() is null or OptionsCredentialsProvider
            ? context.RequestServices.GetRequiredService<IOptionsMonitor<WhatsAppOptions>>().Get(tenant).PhoneNumberId
            : (await CredentialsAsync(context, tenant).ConfigureAwait(false))?.PhoneNumberId;

        return string.Equals(number, phoneNumberId, StringComparison.Ordinal);
    }

    /// <summary>
    /// A tenant's credentials, or nothing when the provider has none for it.
    /// </summary>
    /// <remarks>
    /// Read once per request. With tenants in a database each read is a query, and a secret
    /// rotated halfway through a delivery would otherwise look like another tenant's.
    /// </remarks>
    private static async ValueTask<WhatsAppCredentials?> CredentialsAsync(HttpContext context, string tenant)
    {
        var key = (typeof(WhatsAppCredentials), tenant);

        if (context.Items.TryGetValue(key, out var known))
        {
            return (WhatsAppCredentials?)known;
        }

        WhatsAppCredentials? credentials = null;

        try
        {
            credentials = await context.RequestServices
                .GetRequiredService<IWhatsAppCredentialsProvider>()
                .GetCredentialsAsync(tenant, context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (WhatsAppConfigurationException)
        {
            // No such tenant, or nothing configured for it. Any other failure — a store that
            // is down — escapes as a 500 Meta will retry.
        }

        context.Items[key] = credentials;
        return credentials;
    }

    /// <summary>
    /// Hands a signed delivery the parser refused to whatever the application registered to
    /// keep it, and answers Meta accordingly.
    /// </summary>
    /// <remarks>
    /// Signed, so it did come from Meta; something in it is simply new or malformed. Answering
    /// with an error would have Meta redeliver it for up to seven days and this endpoint
    /// refuse it every time, so it is acknowledged — once the application has had the chance
    /// to keep the body. A keeper that throws fails the delivery, because a store that is
    /// down is exactly what Meta's retry is for. Without a keeper the body goes nowhere, and
    /// the log says so without the body: it carries messages and personal data.
    /// </remarks>
    private static async Task<IResult> KeepUnparsedAsync(
        HttpContext context,
        ReadOnlyMemory<byte> body,
        string tenant,
        WhatsAppException error,
        ILogger logger)
    {
        var keeper = context.RequestServices.GetService<IWhatsAppUnparsedWebhookHandler>();

        if (keeper is null)
        {
            logger.LogError(
                error,
                "A signed webhook delivery for tenant '{Tenant}' could not be parsed and no " +
                "IWhatsAppUnparsedWebhookHandler is registered to keep it, so it is acknowledged " +
                "and lost.",
                tenant);

            return Results.Ok();
        }

        try
        {
            await keeper
                .HandleAsync(
                    new WhatsAppUnparsedWebhook { Body = body, Tenant = tenant, Error = error },
                    context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "A signed webhook delivery for tenant '{Tenant}' could not be parsed, and the " +
                "handler keeping it threw. The delivery is failed so Meta repeats it.",
                tenant);

            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        logger.LogWarning(
            error,
            "A signed webhook delivery for tenant '{Tenant}' could not be parsed and was handed " +
            "to the IWhatsAppUnparsedWebhookHandler to keep.",
            tenant);

        return Results.Ok();
    }

    /// <summary>
    /// The app secret to check a delivery against, or the answer to send instead.
    /// </summary>
    private readonly record struct WebhookSecret(string Tenant, string? AppSecret, IResult? Result);

    /// <summary>Reads one named tenant's app secret.</summary>
    /// <remarks>
    /// Configuration first, so a secret written in <c>appsettings</c> keeps working exactly as
    /// before. Without one there, the credentials provider is asked: a host keeping its tenants
    /// in a database already implements it, and it is where a per-app secret belongs.
    /// </remarks>
    private static async ValueTask<WebhookSecret> SecretAsync(HttpContext context, string tenant, ILogger logger)
    {
        var options = context.RequestServices
            .GetRequiredService<IOptionsMonitor<WhatsAppOptions>>()
            .Get(tenant);

        if (!string.IsNullOrWhiteSpace(options.AppSecret))
        {
            return new WebhookSecret(tenant, options.AppSecret, null);
        }

        // A tenant with no credentials at all has no secret either, and is refused below.
        var credentials = await CredentialsAsync(context, tenant).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(credentials?.AppSecret))
        {
            return new WebhookSecret(tenant, credentials.AppSecret, null);
        }

        // Refusing is the only safe answer. Accepting unsigned deliveries would let anyone
        // who learns the URL feed events into the application.
        logger.LogError(
            "A webhook delivery arrived for tenant '{Tenant}' but no AppSecret is configured " +
            "or supplied by the credentials provider, so it cannot be verified.",
            tenant);

        return new WebhookSecret(
            tenant,
            null,
            Results.StatusCode(StatusCodes.Status500InternalServerError));
    }

    /// <summary>
    /// Works out whose app secret a delivery should be checked against, from the delivery
    /// itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The body is read before it is verified, which is the only order available: the
    /// signature cannot be checked without a secret, and nothing but the body says which
    /// secret. What makes it safe is what the reading is allowed to do — it picks a secret,
    /// and the signature still has to verify against it, so a forged identifier can only ever
    /// cause a refusal. The scan itself reads two property names out of a size-capped buffer
    /// and builds no object graph.
    /// </para>
    /// <para>
    /// One delivery can name several numbers. Meta signs it once, with one app's secret, so
    /// the tenants it names have to agree on one — if they do not, this is not a delivery Meta
    /// could have sent, and it is refused rather than verified against whichever came first.
    /// </para>
    /// </remarks>
    private static async Task<WebhookSecret> ResolveSecretAsync(
        HttpContext context,
        ReadOnlyMemory<byte> body,
        ILogger logger)
    {
        var origins = WhatsAppWebhookParser.ReadOrigins(body.Span);

        if (origins.Count == 0)
        {
            logger.LogWarning(
                "A webhook delivery named no business account or phone number, so there is no " +
                "tenant to verify it against, and it was rejected.");

            return Refused();
        }

        var resolver = context.RequestServices.GetRequiredService<IWhatsAppWebhookTenantResolver>();

        WebhookSecret resolved = default;
        var checkedTenants = new HashSet<string>(StringComparer.Ordinal);

        // Nothing here is verified yet, so a body repeating itself must not repeat the lookups:
        // with tenants in a database each one is a query.
        foreach (var origin in origins.Distinct())
        {
            var tenant = await resolver
                .ResolveAsync(origin, context.RequestAborted)
                .ConfigureAwait(false);

            if (tenant is null)
            {
                logger.LogWarning(
                    "A webhook delivery for phone number {PhoneNumberId} on account " +
                    "{BusinessAccountId} matched no configured tenant and was rejected.",
                    origin.PhoneNumberId ?? "(none)",
                    origin.BusinessAccountId);

                return Refused();
            }

            // Origins that differ can still be one tenant's: one number under many accounts.
            if (!checkedTenants.Add(tenant))
            {
                continue;
            }

            var secret = await SecretAsync(context, tenant, logger).ConfigureAwait(false);
            if (secret.Result is not null)
            {
                return secret;
            }

            if (resolved.AppSecret is null)
            {
                resolved = secret;
                continue;
            }

            if (!string.Equals(resolved.AppSecret, secret.AppSecret, StringComparison.Ordinal))
            {
                logger.LogWarning(
                    "A webhook delivery covered tenants '{First}' and '{Second}', which are on " +
                    "different Meta apps and so have different app secrets. One signature " +
                    "cannot be right for both, so it was rejected.",
                    resolved.Tenant,
                    secret.Tenant);

                return Refused();
            }
        }

        return resolved;

        static WebhookSecret Refused() =>
            new(string.Empty, null, Results.StatusCode(StatusCodes.Status403Forbidden));
    }

    /// <summary>
    /// Hands every event to its handlers, and reports whether they all got through.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One delivery carries many events. A handler that throws on the third must not stop the
    /// fourth from being seen, so each is dispatched on its own, in a service scope of its
    /// own, and a failure is logged and stepped over — otherwise one poisonous event silently
    /// costs you every event behind it.
    /// </para>
    /// <para>
    /// The delivery is still failed at the end, because Meta redelivering it is the only
    /// retry there is and swallowing the failure would lose the message for good. That does
    /// mean the events that did succeed are delivered again on the retry, so handlers have to
    /// be idempotent — which they have to be regardless, since Meta repeats deliveries of its
    /// own accord.
    /// </para>
    /// </remarks>
    private static async Task<IResult> DispatchAsync(
        HttpContext context,
        IReadOnlyList<WhatsAppEvent> events,
        ILogger logger)
    {
        var dispatcher = context.RequestServices.GetRequiredService<WhatsAppWebhookDispatcher>();
        var scopes = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var failed = 0;

        foreach (var notification in events)
        {
            try
            {
                // A scope per event, not per delivery: a scoped DbContext left dirty by one
                // event's failed SaveChanges would otherwise fail every event after it, and
                // every redelivery of the batch with them.
                var scope = scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    await dispatcher
                        .DispatchAsync(scope.ServiceProvider, notification, context.RequestAborted)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The caller hung up. Nothing left to answer.
                throw;
            }
            catch (Exception exception)
            {
                failed++;

                logger.LogError(
                    exception,
                    "A handler for webhook event {EventType} threw. The rest of the delivery is " +
                    "still being processed, and the delivery will be failed so Meta repeats it.",
                    notification.GetType().Name);
            }
        }

        return failed == 0
            ? Results.Ok()
            : Results.StatusCode(StatusCodes.Status500InternalServerError);
    }

    /// <summary>
    /// Reads the whole body, or gives up if it is too large.
    /// </summary>
    /// <returns>
    /// The bytes, or <see langword="null"/> when the limit was passed. Handed back as the
    /// writer rather than as an array: the signature check and the parser both take a span,
    /// so copying up to a megabyte out of it would buy nothing.
    /// </returns>
    private static async Task<ArrayBufferWriter<byte>?> ReadBodyAsync(HttpContext context)
    {
        var reader = context.Request.BodyReader;
        var buffer = new ArrayBufferWriter<byte>(4096);

        while (true)
        {
            var result = await reader.ReadAsync(context.RequestAborted).ConfigureAwait(false);
            var sequence = result.Buffer;

            foreach (var segment in sequence)
            {
                if (buffer.WrittenCount + segment.Length > MaxBodyBytes)
                {
                    reader.AdvanceTo(sequence.Start, sequence.End);
                    return null;
                }

                buffer.Write(segment.Span);
            }

            reader.AdvanceTo(sequence.End);

            if (result.IsCompleted)
            {
                return buffer;
            }
        }
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(WhatsAppWebhookEndpointExtensions));
}
