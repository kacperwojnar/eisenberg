using System.Text.Json;
using System.Text.Json.Nodes;
using Eisenberg.Data;
using Eisenberg.Worker.Interpretation;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Instances;

/// <summary>
/// Builds an organization's records for one model from the readings of all its documents with Claude
/// Haiku. Only <see cref="RecordsRebuildConsumer"/> calls it, one build at a time.
/// </summary>
sealed class InstanceBuilder(IConfiguration configuration, IHttpClientFactory httpFactory, Eisenberg.Worker.Documents.DocumentIndex index, ILogger<InstanceBuilder> logger)
{
    /// <summary>How many records for this organization and model are waiting to be inserted.</summary>
    public static int Staged(EisenbergDb db, Guid organizationId, Guid modelId) =>
        db.ChangeTracker.Entries<FormInstance>().Count(entry => entry.State == EntityState.Added && entry.Entity.OrganizationId == organizationId && entry.Entity.ModelId == modelId);

    /// <summary>
    /// Replaces the generated records of one organization for one model on <paramref name="db"/>
    /// without saving, so the caller can commit them together with its own bookkeeping. Running it
    /// twice gives the same set of records, because the generated ones are replaced, not added to.
    /// </summary>
    public async Task StageRebuildAsync(EisenbergDb db, Guid organizationId, Guid modelId, CancellationToken cancellationToken)
    {
        var readings = await ReadingsAsync(db, organizationId, cancellationToken);
        if (readings.Count == 0)
        {
            var generated = await db.Instances.Where(instance => instance.OrganizationId == organizationId && instance.ModelId == modelId && instance.Generated).ToListAsync(cancellationToken);
            db.Instances.RemoveRange(generated);
            return;
        }
        var total = readings.Sum(reading => reading.Text.Length);
        if (ReadingBudget.NeedsRetrieval(total))
        {
            var version = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == modelId, cancellationToken);
            var query = ReadingBudget.QueryFromModel(version?.ModelJson ?? "{}");
            var hits = await index.SearchAsync(organizationId, query, 24, cancellationToken);
            if (hits.Count > 0)
            {
                logger.LogInformation("Readings for organization {OrganizationId} are {Total} characters; building records from {Count} Qdrant fragments", organizationId, total, hits.Count);
                readings = hits;
            }
        }
        if (!await BuildModelAsync(db, ChatModel(), organizationId, modelId, readings, cancellationToken))
            throw new InvalidOperationException("The record builder returned no records.");
    }

    private static async Task<List<(Guid Id, string Name, string Text)>> ReadingsAsync(EisenbergDb db, Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await db.Files
            .Where(file => file.OrganizationId == organizationId && file.Reading != null && file.Reading != "")
            .Select(file => new { file.Id, file.OriginalFileName, file.Reading })
            .ToListAsync(cancellationToken);
        return rows.Select(file => (file.Id, file.OriginalFileName, file.Reading!)).ToList();
    }

    private IChatModel ChatModel()
    {
        var endpoint = configuration["FOUNDRY_ENDPOINT"]!;
        var apiKey = configuration["FOUNDRY_API_KEY"]!;
        var deployment = string.IsNullOrWhiteSpace(configuration["FOUNDRY_CHAT_DEPLOYMENT"]) ? "claude-haiku-5-5" : configuration["FOUNDRY_CHAT_DEPLOYMENT"]!;
        var http = httpFactory.CreateClient("interpretation");
        return ChatModels.Create(http, endpoint, apiKey, deployment);
    }

    private async Task<bool> BuildModelAsync(EisenbergDb db, IChatModel model, Guid organizationId, Guid modelId, List<(Guid Id, string Name, string Text)> readings, CancellationToken cancellationToken)
    {
        var version = await db.ModelVersions.SingleOrDefaultAsync(item => item.Id == modelId, cancellationToken);
        if (version is null) return true;
        var lists = await db.ChoiceLists.Where(list => list.ModelId == modelId).ToListAsync(cancellationToken);
        var documents = new JsonArray();
        var remaining = 120_000;
        foreach (var reading in readings)
        {
            if (remaining <= 0) break;
            var text = reading.Text.Length <= remaining ? reading.Text : reading.Text[..remaining];
            remaining -= text.Length;
            documents.Add(new JsonObject { ["name"] = reading.Name, ["text"] = text });
        }
        var input = new JsonObject
        {
            ["model"] = JsonNode.Parse(version.ModelJson),
            ["choiceLists"] = new JsonArray(lists.Select(list => (JsonNode?)new JsonObject
            {
                ["id"] = list.Id.ToString(),
                ["complete"] = list.IsComplete,
                ["choices"] = JsonNode.Parse(list.ChoicesJson)
            }).ToArray()),
            ["documents"] = documents
        };
        var history = new List<ChatItem> { new UserText(input.ToJsonString()) };
        JsonNode? answer = null;
        for (var attempt = 0; attempt < 2 && answer is null; attempt++)
        {
            var turn = await model.NextAsync(System, history, [], 16000, cancellationToken);
            answer = Json.FirstValue(turn.Text, node => node?["instances"] is JsonArray);
            if (answer is not null) break;
            history.Add(turn);
            history.Add(new UserText("Return only the JSON object with the instances array."));
        }
        if (answer is null)
        {
            logger.LogWarning("Instance builder returned no instances for model {ModelId}", modelId);
            return false;
        }

        var runtime = FormRuntime.Parse(version.ModelJson, lists.Select(list => (list.Id.ToString(), list.IsComplete, list.ChoicesJson)));
        var stale = await db.Instances.Where(instance => instance.OrganizationId == organizationId && instance.ModelId == modelId && instance.Generated).ToListAsync(cancellationToken);
        db.Instances.RemoveRange(stale);
        var now = DateTimeOffset.UtcNow;
        foreach (var node in Json.Array(answer["instances"]))
        {
            if (node is not JsonObject item || item["values"] is not JsonObject valuesNode) continue;
            var typeName = Json.Str(item["type"]);
            var subclass = item["subclass"] is null || item["subclass"] is JsonValue { } empty && empty.ToJsonString() == "null" ? null : Json.Str(item["subclass"]);
            if (string.IsNullOrWhiteSpace(subclass)) subclass = null;
            var values = valuesNode.ToDictionary(pair => pair.Key, pair => (string?)pair.Value?.ToString());
            var fieldProblems = runtime.Problems(typeName, subclass, values);
            var invalid = fieldProblems.Where(problem => problem.Property is null || !problem.Message.EndsWith(" is required.", StringComparison.Ordinal)).ToList();
            if (invalid.Count > 0)
            {
                logger.LogWarning("Dropped a record for model {ModelId}: {Problems}", modelId, string.Join(" ", invalid.Select(problem => problem.Message)));
                continue;
            }
            var missing = fieldProblems.Where(problem => problem.Property is not null).Select(problem => problem.Property!).ToArray();
            db.Instances.Add(new FormInstance
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                ModelId = modelId,
                TypeName = typeName,
                SubclassName = subclass,
                Label = Json.Str(item["label"]),
                ValuesJson = valuesNode.ToJsonString(),
                SourcesJson = Sources(item["sources"] as JsonObject, readings),
                NeedsReview = missing.Length > 0,
                ReviewJson = JsonSerializer.Serialize(missing),
                Generated = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        return true;
    }

    private const string System = """
        You build records of a form model from the readings of every document in the set. One record's values may come from different documents. Return one JSON object and nothing else:
        {"instances":[{"type":"TypeName","subclass":null,"label":"short name","values":{"propertyName":"value"},"sources":{"propertyName":{"document":"the document name","page":1,"location":"where on the page"}}}]}
        Use a type name from the model. subclass is the subclass name or null. For a property whose choice list is complete, the value is one of that list's stored keys, not the visible label. For an incomplete list, use the value as the documents state it. Omit a property when the documents do not contain it. sources names the document, page, and place for each value that the reading locates. Omit a source when the reading does not say where the value is. Return every record that can be built.
        """;

    private static string Sources(JsonObject? sources, List<(Guid Id, string Name, string Text)> readings)
    {
        if (sources is null) return "{}";
        var stored = new JsonObject();
        foreach (var pair in sources)
        {
            if (pair.Value is not JsonObject source) continue;
            var document = Json.Str(source["document"]);
            var file = readings.FirstOrDefault(reading => string.Equals(reading.Name, document, StringComparison.OrdinalIgnoreCase));
            var entry = new JsonObject
            {
                ["fileName"] = document,
                ["location"] = Location(source["location"])
            };
            if (Page(source["page"]) is int page)
                entry["page"] = page;
            if (file.Id != Guid.Empty)
                entry["fileId"] = file.Id.ToString();
            stored[pair.Key] = entry;
        }
        return stored.ToJsonString();
    }

    private static int? Page(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var page)) return page;
        return value.TryGetValue<double>(out var number) ? (int)number : null;
    }

    private static string Location(JsonNode? node) => node switch
    {
        null => "",
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => node.ToJsonString()
    };
}
