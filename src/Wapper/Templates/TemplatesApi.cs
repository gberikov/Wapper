using System.Runtime.CompilerServices;
using Wapper.Internal;

namespace Wapper.Templates;

/// <summary>Managing the templates of one tenant's WhatsApp Business Account.</summary>
internal sealed class TemplatesApi(GraphApiClient client, string tenant) : ITemplatesApi
{
    /// <summary>Meta refuses more than this many ids on one delete.</summary>
    private const int MaxBulkDelete = 100;

    /// <summary>
    /// The fields to ask for.
    /// </summary>
    /// <remarks>
    /// Most of these come back by default, but not the two a template is most often read
    /// for once it exists: <c>quality_score</c>, which says whether it is about to be paused,
    /// and <c>rejected_reason</c>, which says why review turned it down. Without an explicit
    /// list both are silently absent. <c>degrees_of_freedom_spec</c> — the automatic creative
    /// optimizations — is not returned by default either.
    /// </remarks>
    private const string Fields =
        "id,name,language,category,sub_category,status,parameter_format," +
        "message_send_ttl_seconds,quality_score,rejected_reason,previous_category,components," +
        "degrees_of_freedom_spec";

    public async IAsyncEnumerable<Template> ListAsync(
        TemplateQuery? query = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var accountId = GraphApiClient.RequireBusinessAccount(credentials);
        string? after = null;

        do
        {
            var page = await client.SendAsync(
                    new GraphRequest
                    {
                        Tenant = tenant,
                        Credentials = credentials,
                        Method = HttpMethod.Get,
                        Path = $"{accountId}/message_templates{BuildQuery(query, after)}",
                        Kind = GraphCallKind.Management,
                        Operation = "templates.list",
                    },
                    WhatsAppJsonContext.Default.TemplateListResponse,
                    cancellationToken)
                .ConfigureAwait(false);

            foreach (var item in page.Data ?? [])
            {
                yield return item.ToTemplate();
            }

            after = page.Paging?.NextCursor;
        }
        while (!string.IsNullOrEmpty(after));
    }

    public async Task<Template> GetAsync(
        string templateId,
        CancellationToken cancellationToken = default)
    {
        var id = GraphApiClient.PathSegment(templateId);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        var payload = await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Get,
                    Path = $"{id}?fields={Fields}",
                    Kind = GraphCallKind.Management,
                    Operation = "templates.get",
                },
                WhatsAppJsonContext.Default.TemplateDefinitionPayload,
                cancellationToken)
            .ConfigureAwait(false);

        return payload.ToTemplate();
    }

    public async Task<TemplateAdLinks> GetAdLinksAsync(
        string templateId,
        CancellationToken cancellationToken = default)
    {
        var id = GraphApiClient.PathSegment(templateId);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        var payload = await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Get,
                    Path = $"{id}?fields=ad_id,ad_adset_id,ad_campaign_id,ad_account_id",
                    Kind = GraphCallKind.Management,
                    Operation = "templates.get_ad_links",
                },
                WhatsAppJsonContext.Default.TemplateAdLinksPayload,
                cancellationToken)
            .ConfigureAwait(false);

        return new TemplateAdLinks
        {
            AdId = payload.AdId,
            AdSetId = payload.AdSetId,
            CampaignId = payload.CampaignId,
            AdAccountId = payload.AdAccountId,
        };
    }

    public async Task<TemplateCreationResult> CreateAsync(
        Template template,
        bool allowCategoryChange = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        GuardName(template.Name);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var accountId = GraphApiClient.RequireBusinessAccount(credentials);
        var payload = template.ToPayload(allowCategoryChange);

        var response = await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    Path = $"{accountId}/message_templates",
                    Kind = GraphCallKind.Management,
                    Operation = "templates.create",
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.TemplateDefinitionPayload),
                },
                WhatsAppJsonContext.Default.TemplateCreatedResponse,
                cancellationToken)
            .ConfigureAwait(false);

        return new TemplateCreationResult
        {
            Id = response.Id ?? throw new WhatsAppException(
                "The Cloud API accepted the template but returned no id, so there is nothing " +
                "to match its review outcome against."),
            Status = TemplateMapping.ParseStatus(response.Status),
            // Not necessarily the category that was asked for: with allowCategoryChange set,
            // Meta files a template it considers miscategorised under the right one instead
            // of rejecting it.
            Category = TemplateMapping.ParseCategory(response.Category),
        };
    }

    public async Task UpdateAsync(
        string templateId,
        Template template,
        CancellationToken cancellationToken = default)
    {
        var id = GraphApiClient.PathSegment(templateId);
        ArgumentNullException.ThrowIfNull(template);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        // Only the components go up. Name, language and category are not editable this way,
        // and sending them makes the call fail rather than being ignored — which is also why
        // the category is never translated here: a template read back with one this library
        // does not know is still editable.
        var payload = new TemplateDefinitionPayload
        {
            Components = TemplateMapping.ToComponents(template),
            MessageSendTtlSeconds = template.TimeToLive is { } ttl ? (int)ttl.TotalSeconds : null,
            DegreesOfFreedomSpec = TemplateMapping.CreativeFeatures(template),
        };

        await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    Path = id,
                    Kind = GraphCallKind.Management,
                    Operation = "templates.update",
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.TemplateDefinitionPayload),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task UpdateCategoryAsync(
        string templateId,
        TemplateCategory category,
        CancellationToken cancellationToken = default)
    {
        var id = GraphApiClient.PathSegment(templateId);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var payload = new TemplateDefinitionPayload { Category = TemplateMapping.ToWire(category) };

        await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    Path = id,
                    Kind = GraphCallKind.Management,
                    Operation = "templates.update_category",
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.TemplateDefinitionPayload),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetCreativeFeaturesAsync(
        string templateId,
        CreativeFeatureSet features,
        CancellationToken cancellationToken = default)
    {
        var id = GraphApiClient.PathSegment(templateId);
        var payload = new TemplateDefinitionPayload
        {
            // Nothing but the optimizations: the components stay exactly as Meta holds them,
            // so this is not a content edit and needs no review.
            DegreesOfFreedomSpec = CreativeFeatureMapping.ToSpec(features, nameof(features)),
        };

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Post,
                    Path = id,
                    Kind = GraphCallKind.Management,
                    Operation = "templates.set_creative_features",
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.TemplateDefinitionPayload),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string> UploadHeaderSampleAsync(
        Stream content,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);

        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        return await ResumableUpload
            .UploadAsync(
                client,
                tenant,
                credentials,
                content,
                mimeType,
                "sample",
                "templates.upload_sample",
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task DeleteByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return DeleteAsync($"name={Uri.EscapeDataString(name)}", cancellationToken);
    }

    public Task DeleteAsync(
        string templateId,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateId);
        // Meta wants the name alongside the id, and deletes by name alone if it is missing --
        // which would take every language with it.
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return DeleteAsync(
            $"hsm_id={Uri.EscapeDataString(templateId)}&name={Uri.EscapeDataString(name)}",
            cancellationToken);
    }

    public Task DeleteAsync(
        IEnumerable<string> templateIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(templateIds);

        var ids = templateIds.ToList();

        if (ids.Count == 0)
        {
            return Task.CompletedTask;
        }

        if (ids.Count > MaxBulkDelete)
        {
            throw new ArgumentException(
                $"The Cloud API takes at most {MaxBulkDelete} template ids per delete, and this " +
                $"call passed {ids.Count}. Send them in batches.",
                nameof(templateIds));
        }

        // A JSON-looking array in a query parameter, which is how Meta specifies this one.
        return DeleteAsync(
            $"hsm_ids={Uri.EscapeDataString($"[{string.Join(',', ids)}]")}",
            cancellationToken);
    }

    private async Task DeleteAsync(string query, CancellationToken cancellationToken)
    {
        var credentials = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var accountId = GraphApiClient.RequireBusinessAccount(credentials);

        await client.SendAsync(
                new GraphRequest
                {
                    Tenant = tenant,
                    Credentials = credentials,
                    Method = HttpMethod.Delete,
                    Path = $"{accountId}/message_templates?{query}",
                    Kind = GraphCallKind.Management,
                    Operation = "templates.delete",
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static string BuildQuery(TemplateQuery? query, string? after)
    {
        var parts = new List<string>(7) { $"fields={Fields}" };

        if (query?.Name is { } name)
        {
            parts.Add($"name={Uri.EscapeDataString(name)}");
        }

        if (query?.Status is { } status)
        {
            parts.Add($"status={Uri.EscapeDataString(TemplateMapping.ToWire(status))}");
        }

        if (query?.Category is { } category)
        {
            parts.Add($"category={Uri.EscapeDataString(TemplateMapping.ToWire(category))}");
        }

        if (query?.Language is { } language)
        {
            parts.Add($"language={Uri.EscapeDataString(language)}");
        }

        if (query?.PageSize is { } pageSize)
        {
            parts.Add($"limit={pageSize}");
        }

        if (!string.IsNullOrEmpty(after))
        {
            parts.Add($"after={Uri.EscapeDataString(after)}");
        }

        return "?" + string.Join('&', parts);
    }

    private static void GuardName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // Meta answers a bad name with a bare code 100, which says nothing about what was
        // wrong with it.
        if (name.Length > 512)
        {
            throw new ArgumentException(
                $"A template name is at most 512 characters, and this one is {name.Length}.",
                nameof(name));
        }

        foreach (var character in name)
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
            {
                continue;
            }

            throw new ArgumentException(
                $"A template name may only contain lowercase letters, digits and underscores, " +
                $"and '{name}' contains '{character}'.",
                nameof(name));
        }
    }

    private ValueTask<WhatsAppCredentials> ResolveAsync(CancellationToken cancellationToken) =>
        client.ResolveCredentialsAsync(tenant, cancellationToken);
}
