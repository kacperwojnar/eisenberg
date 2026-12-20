using System.Text.Json;

namespace Eisenberg.Data;

/// <summary>What changed between two form models: types and properties added, removed or renamed in description.</summary>
public static class ModelDiff
{
    public static object Compare(string beforeJson, string afterJson)
    {
        var before = Names(beforeJson);
        var after = Names(afterJson);
        return new
        {
            addedTypes = after.Types.Except(before.Types).OrderBy(name => name).ToArray(),
            removedTypes = before.Types.Except(after.Types).OrderBy(name => name).ToArray(),
            addedProperties = after.Properties.Except(before.Properties).OrderBy(name => name).ToArray(),
            removedProperties = before.Properties.Except(after.Properties).OrderBy(name => name).ToArray()
        };
    }

    private static (HashSet<string> Types, HashSet<string> Properties) Names(string json)
    {
        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            if (!document.RootElement.TryGetProperty("types", out var list) || list.ValueKind != JsonValueKind.Array)
                return (types, properties);
            foreach (var type in list.EnumerateArray())
            {
                var typeName = type.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "" : "";
                if (typeName.Length == 0) continue;
                types.Add(typeName);
                if (!type.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Array) continue;
                foreach (var property in props.EnumerateArray())
                {
                    var propertyName = property.TryGetProperty("name", out var propertyNode) && propertyNode.ValueKind == JsonValueKind.String ? propertyNode.GetString() ?? "" : "";
                    if (propertyName.Length > 0) properties.Add(typeName + "." + propertyName);
                }
            }
        }
        catch (JsonException)
        {
        }
        return (types, properties);
    }
}
