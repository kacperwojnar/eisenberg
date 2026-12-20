namespace Eisenberg.Data;

/// <summary>
/// Haiku receives the whole set of readings while they fit. Past that budget the record builder
/// asks Qdrant for the fragments closest to the model, instead of cutting the text off.
/// </summary>
public static class ReadingBudget
{
    public const int MaxCharacters = 120_000;

    public static bool NeedsRetrieval(int totalCharacters) => totalCharacters > MaxCharacters;

    public static string QueryFromModel(string modelJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(modelJson);
            if (!document.RootElement.TryGetProperty("types", out var types) || types.ValueKind != System.Text.Json.JsonValueKind.Array)
                return "form record";
            var parts = new List<string>();
            foreach (var type in types.EnumerateArray())
            {
                if (type.TryGetProperty("name", out var typeName) && typeName.ValueKind == System.Text.Json.JsonValueKind.String)
                    parts.Add(typeName.GetString() ?? "");
                if (!type.TryGetProperty("properties", out var properties) || properties.ValueKind != System.Text.Json.JsonValueKind.Array)
                    continue;
                foreach (var property in properties.EnumerateArray())
                {
                    if (property.TryGetProperty("name", out var name) && name.ValueKind == System.Text.Json.JsonValueKind.String)
                        parts.Add(name.GetString() ?? "");
                    if (property.TryGetProperty("description", out var description) && description.ValueKind == System.Text.Json.JsonValueKind.String)
                        parts.Add(description.GetString() ?? "");
                }
            }
            var query = string.Join(" ", parts.Where(part => part.Length > 0));
            return query.Length == 0 ? "form record" : query.Length > 2000 ? query[..2000] : query;
        }
        catch (System.Text.Json.JsonException)
        {
            return "form record";
        }
    }
}
