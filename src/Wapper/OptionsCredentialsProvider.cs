using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Wapper.Internal;

namespace Wapper;

/// <summary>
/// Reads credentials straight out of <see cref="WhatsAppOptions"/>, which is what an
/// application with a fixed set of phone numbers wants. Replace it in the container to
/// resolve tenants from a database instead.
/// </summary>
internal sealed class OptionsCredentialsProvider(
    IOptionsMonitor<WhatsAppOptions> options,
    WhatsAppTenantNames tenants,
    IConfiguration? configuration)
    : IWhatsAppCredentialsProvider
{
    public ValueTask<WhatsAppCredentials> GetCredentialsAsync(
        string tenant,
        CancellationToken cancellationToken = default)
    {
        var tenantOptions = options.Get(tenant);
        var described = string.IsNullOrEmpty(tenant) ? "the default tenant" : $"tenant '{tenant}'";

        if (string.IsNullOrWhiteSpace(tenantOptions.AccessToken))
        {
            throw new WhatsAppConfigurationException(
                $"No access token is configured for {described}. Set WhatsApp:AccessToken, or " +
                $"register an {nameof(IWhatsAppCredentialsProvider)} that resolves credentials " +
                "from your own store.");
        }

        if (string.IsNullOrWhiteSpace(tenantOptions.PhoneNumberId))
        {
            throw new WhatsAppConfigurationException(
                $"No phone number id is configured for {described}. Set WhatsApp:PhoneNumberId, or " +
                $"register an {nameof(IWhatsAppCredentialsProvider)} that resolves credentials " +
                "from your own store.");
        }

        // Any name at all inherits the shared section, so a mistyped tenant would otherwise
        // send as the default number: somebody else's business. A name nobody configured that
        // still brings a number of its own was set up through the options system, and is fine.
        if (!tenants.IsConfigured(tenant, configuration)
            && string.Equals(
                tenantOptions.PhoneNumberId,
                options.Get(WhatsAppTenant.Default).PhoneNumberId,
                StringComparison.Ordinal))
        {
            throw new WhatsAppConfigurationException(
                $"There is no {described}: it is neither registered nor listed under " +
                $"WhatsApp:Tenants, and sending as the default tenant instead is refused. Add it, or " +
                $"register an {nameof(IWhatsAppCredentialsProvider)} that resolves credentials " +
                "from your own store.");
        }

        return ValueTask.FromResult(new WhatsAppCredentials
        {
            AccessToken = tenantOptions.AccessToken,
            PhoneNumberId = tenantOptions.PhoneNumberId,
            WhatsAppBusinessAccountId = tenantOptions.WhatsAppBusinessAccountId,
            MessagingAccountId = tenantOptions.MessagingAccountId,
            AppId = tenantOptions.AppId,
        });
    }
}
