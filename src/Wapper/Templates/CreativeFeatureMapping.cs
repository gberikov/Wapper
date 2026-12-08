using System.Text.Json;

namespace Wapper.Templates;

/// <summary>
/// Between <see cref="CreativeFeatureSet"/> and <c>degrees_of_freedom_spec</c>, which Meta
/// writes in one shape and reads back in two others.
/// </summary>
internal static class CreativeFeatureMapping
{
    /// <summary>
    /// The <c>degrees_of_freedom_spec</c> object to send:
    /// <c>{"creative_features_spec":{"image_touchups":{"enroll_status":"OPT_OUT"}}}</c>.
    /// </summary>
    /// <exception cref="ArgumentException">Nothing in the set can be written.</exception>
    public static JsonElement ToSpec(CreativeFeatureSet features, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(features, parameterName);

        using var buffer = new MemoryStream();
        var written = 0;

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("creative_features_spec");

            foreach (var (key, enrollment) in features.Features)
            {
                // Unknown is what Meta sent and this library could not name. Leaving it out
                // leaves Meta's value alone, which is the only safe thing to do with it.
                var status = enrollment switch
                {
                    CreativeFeatureEnrollment.OptIn => "OPT_IN",
                    CreativeFeatureEnrollment.OptOut => "OPT_OUT",
                    _ => null,
                };

                if (status is null)
                {
                    continue;
                }

                writer.WriteStartObject(key);
                writer.WriteString("enroll_status", status);
                writer.WriteEndObject();
                written++;
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (written == 0)
        {
            throw new ArgumentException(
                "There is no optimization to set: the set is empty, or holds only values read " +
                "as Unknown, which are never written back.",
                parameterName);
        }

        return JsonDocument.Parse(buffer.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Reads <c>degrees_of_freedom_spec</c> in any of the shapes Meta documents, and an empty
    /// set from anything else rather than failing the read it came with.
    /// </summary>
    /// <remarks>
    /// A template reads back as <c>{"creative_features_spec":[{"key":"IMAGE_TOUCHUPS","value":{"enroll_status":"OPT_OUT"}}]}</c>,
    /// an account as <c>{"data":[{"creative_features_spec":[{"image_touchups":"OPT_IN"}]}]}</c>,
    /// and the write shape is accepted too.
    /// </remarks>
    public static CreativeFeatureSet FromSpec(JsonElement spec)
    {
        var features = new Dictionary<string, CreativeFeatureEnrollment>(StringComparer.Ordinal);
        Collect(spec, features);

        return features.Count == 0 ? CreativeFeatureSet.Empty : new CreativeFeatureSet { Features = features };
    }

    private static void Collect(JsonElement element, Dictionary<string, CreativeFeatureEnrollment> features)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, features);
                }

                break;

            case JsonValueKind.Object when element.TryGetProperty("data", out var data):
                Collect(data, features);
                break;

            case JsonValueKind.Object when element.TryGetProperty("creative_features_spec", out var spec):
                ReadFeatures(spec, features);
                break;
        }
    }

    private static void ReadFeatures(JsonElement spec, Dictionary<string, CreativeFeatureEnrollment> features)
    {
        switch (spec.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in spec.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    // {"key": "IMAGE_TOUCHUPS", "value": {"enroll_status": "OPT_OUT"}}
                    if (item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String)
                    {
                        Add(features, key.GetString(), item.TryGetProperty("value", out var value) ? value : default);
                        continue;
                    }

                    // {"image_touchups": "OPT_IN", ...}
                    ReadMap(item, features);
                }

                break;

            case JsonValueKind.Object:
                ReadMap(spec, features);
                break;
        }
    }

    private static void ReadMap(JsonElement map, Dictionary<string, CreativeFeatureEnrollment> features)
    {
        foreach (var property in map.EnumerateObject())
        {
            Add(features, property.Name, property.Value);
        }
    }

    /// <summary>Records one key, whether its value is a bare status or an object holding one.</summary>
    private static void Add(Dictionary<string, CreativeFeatureEnrollment> features, string? key, JsonElement value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var status = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Object when value.TryGetProperty("enroll_status", out var enroll)
                && enroll.ValueKind == JsonValueKind.String => enroll.GetString(),
            _ => null,
        };

        features[key.ToLowerInvariant()] = status?.ToUpperInvariant() switch
        {
            "OPT_IN" => CreativeFeatureEnrollment.OptIn,
            "OPT_OUT" => CreativeFeatureEnrollment.OptOut,
            _ => CreativeFeatureEnrollment.Unknown,
        };
    }
}
