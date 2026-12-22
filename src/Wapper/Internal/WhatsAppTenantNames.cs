using Microsoft.Extensions.Configuration;

namespace Wapper.Internal;

/// <summary>
/// The tenant names registered in code.
/// </summary>
/// <remarks>
/// <para>
/// <c>IOptionsMonitor</c> resolves a tenant by name and cannot be asked which names exist, so
/// anything that has to look at every tenant — resolving a webhook delivery to one, for
/// instance — needs the list kept separately.
/// </para>
/// <para>
/// Written while the container is being built and read only once it is running, which is why
/// it is registered as an instance and needs no locking.
/// </para>
/// <para>
/// Names that appear only in configuration are not here. <c>AddWhatsApp()</c> binds a tenant
/// the first time it is asked for and never enumerates them, so a tenant added to a config map
/// after startup has no registration to have been part of; a reader unions this with what the
/// configuration says.
/// </para>
/// </remarks>
internal sealed class WhatsAppTenantNames
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal) { WhatsAppTenant.Default };

    /// <summary>Records a tenant registered in code.</summary>
    public void Add(string tenant) => _names.Add(tenant);

    /// <summary>Whether a name has already been recorded.</summary>
    public bool Contains(string tenant) => _names.Contains(tenant);

    /// <summary>
    /// Whether a name was registered in code or is listed under <c>WhatsApp:Tenants</c>.
    /// </summary>
    /// <remarks>
    /// Compared with the entries rather than looked up as a path, where a name with a colon in
    /// it would reach inside another tenant's. Configuration keys ignore case, and so does this.
    /// </remarks>
    public bool IsConfigured(string tenant, IConfiguration? configuration) =>
        Contains(tenant)
        || (configuration?
            .GetSection(WhatsAppOptions.SectionName)
            .GetSection(WhatsAppOptions.TenantsSectionName)
            .GetChildren()
            .Any(entry => string.Equals(entry.Key, tenant, StringComparison.OrdinalIgnoreCase)) ?? false);

    /// <summary>The recorded names, in no particular order.</summary>
    public IReadOnlyCollection<string> Registered => _names;
}
