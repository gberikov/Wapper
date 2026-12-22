using System.Text.Json.Serialization;

namespace Wapper.Internal;

/// <summary>Wire shape of <c>health_status</c>, the same on a Flow and a phone number.</summary>
internal sealed class MessagingHealthPayload
{
    [JsonPropertyName("can_send_message")]
    public string? CanSendMessage { get; set; }

    [JsonPropertyName("entities")]
    public List<MessagingHealthEntityPayload>? Entities { get; set; }

    public MessagingHealth ToHealth() => new()
    {
        CanSendMessage = Parse(CanSendMessage),
        RawCanSendMessage = CanSendMessage,
        Entities = [.. (Entities ?? []).Select(entity => new MessagingHealthEntity
        {
            EntityType = entity.EntityType,
            Id = entity.Id,
            CanSendMessage = Parse(entity.CanSendMessage),
            RawCanSendMessage = entity.CanSendMessage,
            Errors = [.. (entity.Errors ?? []).Select(error => new MessagingHealthError
            {
                Code = error.ErrorCode,
                Description = error.ErrorDescription,
                PossibleSolution = error.PossibleSolution,
            })],
            AdditionalInfo = entity.AdditionalInfo ?? [],
        })],
    };

    private static MessagingAvailability Parse(string? value) => value?.ToUpperInvariant() switch
    {
        "AVAILABLE" => MessagingAvailability.Available,
        "LIMITED" => MessagingAvailability.Limited,
        "BLOCKED" => MessagingAvailability.Blocked,
        _ => MessagingAvailability.Unknown,
    };
}

internal sealed class MessagingHealthEntityPayload
{
    [JsonPropertyName("entity_type")]
    public string? EntityType { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("can_send_message")]
    public string? CanSendMessage { get; set; }

    [JsonPropertyName("errors")]
    public List<MessagingHealthErrorPayload>? Errors { get; set; }

    [JsonPropertyName("additional_info")]
    public List<string>? AdditionalInfo { get; set; }
}

internal sealed class MessagingHealthErrorPayload
{
    [JsonPropertyName("error_code")]
    public int ErrorCode { get; set; }

    [JsonPropertyName("error_description")]
    public string? ErrorDescription { get; set; }

    [JsonPropertyName("possible_solution")]
    public string? PossibleSolution { get; set; }
}
