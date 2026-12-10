using System.Text.Json;
using ProcessEngine.Core.Definitions;

namespace ProcessEngine.Application.Commands;

internal static class PayloadRules
{
    internal const string Input = "inputFields";
    internal const string Result = "resultFields";

    internal static void ValidateSettings(Node node, JsonElement settings)
    {
        Validate(Input, NodeKind.Start);
        Validate(Result, NodeKind.UserTask);

        void Validate(string key, NodeKind allowedKind)
        {
            if (!settings.TryGetProperty(key, out var fields))
                return;
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (node.Kind != allowedKind || fields.ValueKind != JsonValueKind.Object ||
                fields.EnumerateObject().Any(field => string.IsNullOrWhiteSpace(field.Name) || !names.Add(field.Name) ||
                    field.Value.ValueKind != JsonValueKind.String ||
                    field.Value.GetString() is not ("string" or "number" or "boolean" or "object" or "array")))
            {
                throw new ProcessProblem(422, "invalid_definition", "Invalid payload field settings.",
                    [new("invalid_payload_fields", $"Invalid {key} settings for {node.Kind}.", node.Id)]);
            }
        }
    }

    internal static void Require(JsonElement nodeSettings, string nodeId, string key, JsonElement? payload)
    {
        if (!nodeSettings.TryGetProperty(nodeId, out var node) || !node.TryGetProperty(key, out var fields))
            return;

        foreach (var field in fields.EnumerateObject())
        {
            if (payload is not { ValueKind: JsonValueKind.Object } obj ||
                !obj.TryGetProperty(field.Name, out var value) ||
                !Matches(value.ValueKind, field.Value.GetString()))
            {
                throw new ProcessProblem(400, "bad_request",
                    $"Field '{field.Name}' must be present and have type '{field.Value.GetString()}'.");
            }
        }
    }

    private static bool Matches(JsonValueKind kind, string? type) => type switch
    {
        "string" => kind == JsonValueKind.String,
        "number" => kind == JsonValueKind.Number,
        "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
        "object" => kind == JsonValueKind.Object,
        "array" => kind == JsonValueKind.Array,
        _ => false
    };
}
