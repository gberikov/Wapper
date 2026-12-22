using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Wapper.Internal;

namespace Wapper.Webhooks;

/// <summary>
/// Matches a delivery against the phone numbers and business accounts in
/// <see cref="WhatsAppOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// Walks the configured tenants, which is right for the handful an application writes down
/// and wrong for a host with thousands — that one registers an
/// <see cref="IWhatsAppWebhookTenantResolver"/> backed by its own store, the same way it
/// replaces <see cref="IWhatsAppCredentialsProvider"/>.
/// </para>
/// <para>
/// The configuration is optional and read for the tenants nothing enumerated: with
/// <c>AddWhatsApp()</c> a tenant is bound the first time it is asked for, so the names under
/// <c>WhatsApp:Tenants</c> were never part of a registration.
/// </para>
/// </remarks>
internal sealed class OptionsWebhookTenantResolver(
    IOptionsMonitor<WhatsAppOptions> options,
    WhatsAppTenantNames tenants,
    IConfiguration? configuration)
    : IWhatsAppWebhookTenantResolver
{
    public ValueTask<string?> ResolveAsync(
        WhatsAppWebhookOrigin origin,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Resolve(origin));

    private string? Resolve(WhatsAppWebhookOrigin origin)
    {
        string? best = null;
        var bestRank = 0;

        foreach (var tenant in Candidates())
        {
            // The first of equals wins. Several tenants usually share an account, and any of
            // them will do: what is being resolved is which app secret the delivery was signed
            // with, and tenants on one account are on one app.
            if (Rank(options.Get(tenant), origin) is var rank && rank > bestRank)
            {
                (best, bestRank) = (tenant, rank);
            }
        }

        return best;
    }

    /// <summary>How well a tenant fits a delivery; zero when it does not.</summary>
    /// <remarks>
    /// The number always outweighs the account, so a delivery cannot be claimed by naming
    /// one's own account beside somebody else's number. The account decides between tenants
    /// that share a number. A number on its own is still enough, so a tenant whose account id
    /// is wrong or missing keeps receiving.
    /// </remarks>
    private static int Rank(WhatsAppOptions tenant, WhatsAppWebhookOrigin origin)
    {
        var account =
            Same(tenant.MessagingAccountId, origin.BusinessAccountId) ? 2
            : Same(tenant.WhatsAppBusinessAccountId, origin.BusinessAccountId) ? 1
            : 0;

        if (!Same(tenant.PhoneNumberId, origin.PhoneNumberId))
        {
            // An account-level delivery names no number, so there is only the account to go on.
            return account;
        }

        var namesNoAccount = string.IsNullOrWhiteSpace(tenant.MessagingAccountId)
            && string.IsNullOrWhiteSpace(tenant.WhatsAppBusinessAccountId);

        return account > 0 ? 4 + account : namesNoAccount ? 4 : 3;
    }

    private static bool Same(string? configured, string? named) =>
        !string.IsNullOrEmpty(named) && string.Equals(configured, named, StringComparison.Ordinal);

    /// <summary>Every tenant name worth asking the options about.</summary>
    private IEnumerable<string> Candidates()
    {
        foreach (var tenant in tenants.Registered)
        {
            yield return tenant;
        }

        var section = configuration?
            .GetSection(WhatsAppOptions.SectionName)
            .GetSection(WhatsAppOptions.TenantsSectionName);

        foreach (var tenant in section?.GetChildren() ?? [])
        {
            if (!tenants.Contains(tenant.Key))
            {
                yield return tenant.Key;
            }
        }
    }
}
