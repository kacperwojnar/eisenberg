using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eisenberg.Data;

/// <summary>A record as it will be stored under the new model.</summary>
public sealed record MigratedRecord(Guid FromInstanceId, string TypeName, string? SubclassName, string Label, Dictionary<string, string?> Values, string SourcesJson, bool Generated);

/// <summary>Something the admin should see before accepting: a dropped value or a dropped record.</summary>
public sealed record MigrationProblem(Guid InstanceId, string Label, string? Property, string Message);

public sealed record MigrationResult(IReadOnlyList<MigratedRecord> Kept, IReadOnlyList<MigrationProblem> Problems, int Dropped);

/// <summary>
/// Moves records from one model to another by type and property name. A value the new model has no
/// property for, or that fails the new property's checks, is dropped and listed. A record whose type
/// is gone, or that still fails after its bad values are dropped, is dropped and listed.
/// </summary>
public static class RecordMigrations
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static MigrationResult Migrate(FormRuntime target, IEnumerable<FormInstance> instances)
    {
        var kept = new List<MigratedRecord>();
        var problems = new List<MigrationProblem>();
        var dropped = 0;
        foreach (var instance in instances)
        {
            var subclass = instance.SubclassName;
            if (!target.HasType(instance.TypeName))
            {
                problems.Add(new MigrationProblem(instance.Id, instance.Label, null, $"Type {instance.TypeName} is not in the new model. The record is dropped."));
                dropped++;
                continue;
            }
            if (!string.IsNullOrWhiteSpace(subclass) && !target.HasType(subclass))
            {
                problems.Add(new MigrationProblem(instance.Id, instance.Label, null, $"Subclass {subclass} is not in the new model. The record keeps type {instance.TypeName}."));
                subclass = null;
            }

            var properties = target.PropertiesOf(instance.TypeName, subclass)
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Values(instance.ValuesJson))
            {
                if (properties.Contains(pair.Key))
                    values[pair.Key] = pair.Value;
                else if (!string.IsNullOrWhiteSpace(pair.Value))
                    problems.Add(new MigrationProblem(instance.Id, instance.Label, pair.Key, $"{pair.Key} is not in the new model. Its value is dropped."));
            }

            foreach (var problem in target.Problems(instance.TypeName, subclass, values).Where(p => p.Property is not null))
            {
                if (!values.TryGetValue(problem.Property!, out var value) || string.IsNullOrWhiteSpace(value)) continue;
                values.Remove(problem.Property!);
                problems.Add(new MigrationProblem(instance.Id, instance.Label, problem.Property, problem.Message + " The value is dropped."));
            }

            var remaining = target.Problems(instance.TypeName, subclass, values);
            if (remaining.Count > 0)
            {
                problems.Add(new MigrationProblem(instance.Id, instance.Label, null, "The record is dropped: " + string.Join(" ", remaining.Select(p => p.Message))));
                dropped++;
                continue;
            }

            kept.Add(new MigratedRecord(instance.Id, instance.TypeName, subclass, instance.Label, values, KeepSources(instance.SourcesJson, values.Keys), instance.Generated));
        }
        return new MigrationResult(kept, problems, dropped);
    }

    public static string Snapshot(IEnumerable<FormInstance> instances) =>
        JsonSerializer.Serialize(instances.Select(i => new { i.Id, i.TypeName, i.SubclassName, i.Label, values = JsonNode.Parse(Empty(i.ValuesJson)), sources = JsonNode.Parse(Empty(i.SourcesJson)), i.Generated }), Options);

    public static string Serialize(IEnumerable<MigratedRecord> records) => JsonSerializer.Serialize(records, Options);

    public static IReadOnlyList<MigratedRecord> ReadMigrated(string json) =>
        JsonSerializer.Deserialize<List<MigratedRecord>>(string.IsNullOrWhiteSpace(json) ? "[]" : json, Options) ?? [];

    public static string Serialize(IEnumerable<MigrationProblem> problems) => JsonSerializer.Serialize(problems, Options);

    private static Dictionary<string, string?> Values(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(Empty(json));
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString())
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string KeepSources(string json, IEnumerable<string> keep)
    {
        try
        {
            if (JsonNode.Parse(Empty(json)) is not JsonObject sources) return "{}";
            var names = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in sources.Select(pair => pair.Key).Where(name => !names.Contains(name)).ToList())
                sources.Remove(name);
            return sources.ToJsonString();
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    private static string Empty(string json) => string.IsNullOrWhiteSpace(json) ? "{}" : json;
}
