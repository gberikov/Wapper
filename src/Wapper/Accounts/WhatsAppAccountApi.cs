using Wapper.Flows;
using Wapper.Internal;
using Wapper.Templates;

namespace Wapper.Accounts;

/// <summary>One tenant's WhatsApp Business Account.</summary>
internal sealed class WhatsAppAccountApi(GraphApiClient client, string tenant) : IWhatsAppAccountApi
{
    /// <summary>The account fields the Marketing Messages API settings are read from.</summary>
    private const string MarketingMessagesFields =
        "marketing_messages_onboarding_status,disable_marketing_messages_on_cloud_api,degrees_of_freedom_spec";

    private const string AccountFields =
        "id,name,timezone_id,message_template_namespace,account_review_status," +
        "business_verification_status,country,ownership_type,primary_business_location";

    public async Task<WhatsAppAccount> GetAsync(CancellationToken cancellationToken = default)
    {
        var response = await client.SendAsync(
                await RequestAsync(HttpMethod.Get, $"?fields={AccountFields}", "account.get", cancellationToken)
                    .ConfigureAwait(false),
                WhatsAppJsonContext.Default.WhatsAppAccountPayload,
                cancellationToken)
            .ConfigureAwait(false);

        return new WhatsAppAccount
        {
            Id = response.Id ?? string.Empty,
            Name = response.Name,
            TimeZoneId = response.TimeZoneId,
            MessageTemplateNamespace = response.MessageTemplateNamespace,
            ReviewStatus = response.AccountReviewStatus?.ToUpperInvariant() switch
            {
                "APPROVED" => AccountReviewStatus.Approved,
                "DEFERRED" => AccountReviewStatus.Deferred,
                "PENDING" => AccountReviewStatus.Pending,
                "REJECTED" => AccountReviewStatus.Rejected,
                _ => AccountReviewStatus.Unknown,
            },
            RawReviewStatus = response.AccountReviewStatus,
            BusinessVerificationStatus = response.BusinessVerificationStatus?.ToUpperInvariant() switch
            {
                "EXPIRED" => BusinessVerificationStatus.Expired,
                "FAILED" => BusinessVerificationStatus.Failed,
                "INELIGIBLE" => BusinessVerificationStatus.Ineligible,
                "NOT_VERIFIED" => BusinessVerificationStatus.NotVerified,
                "PENDING" => BusinessVerificationStatus.Pending,
                "PENDING_NEED_MORE_INFO" => BusinessVerificationStatus.PendingNeedMoreInfo,
                "PENDING_SUBMISSION" => BusinessVerificationStatus.PendingSubmission,
                "REJECTED" => BusinessVerificationStatus.Rejected,
                "REVOKED" => BusinessVerificationStatus.Revoked,
                "VERIFIED" => BusinessVerificationStatus.Verified,
                _ => BusinessVerificationStatus.Unknown,
            },
            RawBusinessVerificationStatus = response.BusinessVerificationStatus,
            Country = response.Country,
            OwnershipType = response.OwnershipType?.ToUpperInvariant() switch
            {
                "CLIENT_OWNED" => AccountOwnershipType.ClientOwned,
                "ON_BEHALF_OF" => AccountOwnershipType.OnBehalfOf,
                "SELF" => AccountOwnershipType.Self,
                _ => AccountOwnershipType.Unknown,
            },
            RawOwnershipType = response.OwnershipType,
            PrimaryBusinessLocation = response.PrimaryBusinessLocation,
        };
    }

    public async Task<IReadOnlyList<SubscribedApp>> GetSubscribedAppsAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await client.SendAsync(
                await RequestAsync(HttpMethod.Get, "subscribed_apps", "account.get_subscribed_apps", cancellationToken)
                    .ConfigureAwait(false),
                WhatsAppJsonContext.Default.SubscribedAppListResponse,
                cancellationToken)
            .ConfigureAwait(false);

        return
        [
            .. (response.Data ?? [])
                .Where(app => app.Data is not null)
                .Select(app => new SubscribedApp
                {
                    Id = app.Data!.Id,
                    Name = app.Data.Name,
                    Link = app.Data.Link,
                    OverrideCallbackUrl = FlowMapping.ParseUri(app.OverrideCallbackUri),
                }),
        ];
    }

    public async Task SubscribeAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync(
                await RequestAsync(HttpMethod.Post, "subscribed_apps", "account.subscribe", cancellationToken)
                    .ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);

    public async Task SubscribeAsync(
        Uri callbackUrl,
        string verifyToken,
        CancellationToken cancellationToken = default)
    {
        var payload = WebhookOverridePayload.Create(callbackUrl, verifyToken);
        var request = await RequestAsync(HttpMethod.Post, "subscribed_apps", "account.subscribe", cancellationToken)
            .ConfigureAwait(false);

        await client.SendAsync(
                request with
                {
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.WebhookOverridePayload),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task UnsubscribeAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync(
                await RequestAsync(HttpMethod.Delete, "subscribed_apps", "account.unsubscribe", cancellationToken)
                    .ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);

    public async Task<MarketingMessagesSettings> GetMarketingMessagesSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await client.SendAsync(
                await RequestAsync(
                        HttpMethod.Get,
                        $"?fields={MarketingMessagesFields}",
                        "account.get_marketing_messages_settings",
                        cancellationToken)
                    .ConfigureAwait(false),
                WhatsAppJsonContext.Default.MarketingMessagesSettingsPayload,
                cancellationToken)
            .ConfigureAwait(false);

        return new MarketingMessagesSettings
        {
            OnboardingStatus = response.OnboardingStatus?.ToUpperInvariant() switch
            {
                "ELIGIBLE" => MarketingMessagesOnboardingStatus.Eligible,
                "ONBOARDED" => MarketingMessagesOnboardingStatus.Onboarded,
                "PENDING_VALID_PAYMENT_METHOD" => MarketingMessagesOnboardingStatus.PendingValidPaymentMethod,
                "PENDING_INTERNAL_SETUP" => MarketingMessagesOnboardingStatus.PendingInternalSetup,
                "INELIGIBLE_ON_BEHALF_OF_WABA" => MarketingMessagesOnboardingStatus.IneligibleOnBehalfOfWaba,
                "INELIGIBLE_INACTIVE_OR_RESTRICTED" => MarketingMessagesOnboardingStatus.IneligibleInactiveOrRestricted,
                "INELIGIBLE_COUNTRY_NOT_SUPPORTED" => MarketingMessagesOnboardingStatus.IneligibleCountryNotSupported,
                "INELIGIBLE_USING_WHATSAPP_BUSINESS_APP" => MarketingMessagesOnboardingStatus.IneligibleUsingWhatsAppBusinessApp,
                _ => MarketingMessagesOnboardingStatus.Unknown,
            },
            RawOnboardingStatus = response.OnboardingStatus,
            MarketingDisabledOnCloudApi = response.DisableMarketingMessagesOnCloudApi,
            CreativeFeatures = response.DegreesOfFreedomSpec is { ValueKind: System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array } spec
                ? CreativeFeatureMapping.FromSpec(spec)
                : CreativeFeatureSet.Empty,
        };
    }

    public Task SetMarketingDisabledOnCloudApiAsync(
        bool disabled,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            new MarketingMessagesSettingsPayload { DisableMarketingMessagesOnCloudApi = disabled },
            "account.set_marketing_disabled_on_cloud_api",
            cancellationToken);

    public Task SetCreativeFeaturesAsync(
        CreativeFeatureSet features,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            new MarketingMessagesSettingsPayload
            {
                // Checked before the call, so an empty set is refused rather than sent.
                DegreesOfFreedomSpec = CreativeFeatureMapping.ToSpec(features, nameof(features)),
            },
            "account.set_creative_features",
            cancellationToken);

    private async Task WriteAsync(
        MarketingMessagesSettingsPayload payload,
        string operation,
        CancellationToken cancellationToken)
    {
        var request = await RequestAsync(HttpMethod.Post, string.Empty, operation, cancellationToken)
            .ConfigureAwait(false);

        // The account answers with its id, which says nothing the caller does not know.
        await client.SendAsync(
                request with
                {
                    Content = GraphContent.Json(
                        payload,
                        WhatsAppJsonContext.Default.MarketingMessagesSettingsPayload),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <param name="method">The HTTP method.</param>
    /// <param name="edge">
    /// What follows the account id: an edge such as <c>subscribed_apps</c>, a query starting
    /// with <c>?</c>, or nothing for the account itself.
    /// </param>
    /// <param name="operation">The span name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    private async Task<GraphRequest> RequestAsync(
        HttpMethod method,
        string edge,
        string operation,
        CancellationToken cancellationToken)
    {
        var credentials = await client.ResolveCredentialsAsync(tenant, cancellationToken)
            .ConfigureAwait(false);
        var accountId = GraphApiClient.RequireBusinessAccount(credentials);

        return new GraphRequest
        {
            Tenant = tenant,
            Credentials = credentials,
            Method = method,
            Path = edge.Length == 0 || edge[0] == '?' ? $"{accountId}{edge}" : $"{accountId}/{edge}",
            Kind = GraphCallKind.Management,
            Operation = operation,
        };
    }
}
