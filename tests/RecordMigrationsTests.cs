using Eisenberg.Data;
using Xunit;

namespace Eisenberg.Tests;

public class RecordMigrationsTests
{
    private const string NewModel = """
    {
      "types": [
        {
          "name": "Driver",
          "properties": [
            { "name": "name", "kind": "text", "required": true, "controls": [] },
            { "name": "start", "kind": "date", "required": false, "controls": [] },
            { "name": "fuel", "kind": "choice", "required": false, "choiceListId": "fuel", "controls": [] }
          ]
        }
      ]
    }
    """;

    private static readonly FormRuntime Target = FormRuntime.Parse(NewModel, [("fuel", true, """{"choices":[{"value":"petrol","text":"Benzyna"}]}""")]);

    private static FormInstance Record(string type, string values, string sources = "{}", bool generated = true) => new()
    {
        Id = Guid.NewGuid(),
        TypeName = type,
        Label = "Ada",
        ValuesJson = values,
        SourcesJson = sources,
        Generated = generated
    };

    [Fact]
    public void Matching_values_are_kept_with_their_sources()
    {
        var record = Record("Driver", """{"name":"Ada","start":"1990-01-02","fuel":"petrol"}""", """{"name":{"fileName":"a.txt"},"gone":{"fileName":"b.txt"}}""", generated: false);

        var result = RecordMigrations.Migrate(Target, [record]);

        var kept = Assert.Single(result.Kept);
        Assert.Equal("Ada", kept.Values["name"]);
        Assert.Equal("petrol", kept.Values["fuel"]);
        Assert.False(kept.Generated);
        Assert.Contains("\"name\"", kept.SourcesJson);
        Assert.DoesNotContain("gone", kept.SourcesJson);
        Assert.Empty(result.Problems);
        Assert.Equal(0, result.Dropped);
    }

    [Fact]
    public void A_value_with_no_property_or_a_failing_check_is_dropped_and_listed()
    {
        var record = Record("Driver", """{"name":"Ada","start":"not a date","fuel":"diesel","colour":"red"}""");

        var result = RecordMigrations.Migrate(Target, [record]);

        var kept = Assert.Single(result.Kept);
        Assert.Equal(["name"], kept.Values.Keys);
        Assert.Contains(result.Problems, p => p.Property == "colour");
        Assert.Contains(result.Problems, p => p.Property == "start");
        Assert.Contains(result.Problems, p => p.Property == "fuel");
    }

    [Fact]
    public void A_record_whose_type_is_gone_or_that_misses_a_required_value_is_dropped()
    {
        var unknownType = Record("Vehicle", """{"name":"Ada"}""");
        var missingName = Record("Driver", """{"start":"1990-01-02"}""");

        var result = RecordMigrations.Migrate(Target, [unknownType, missingName]);

        Assert.Empty(result.Kept);
        Assert.Equal(2, result.Dropped);
        Assert.Equal(2, result.Problems.Count(p => p.Property is null));
    }

    [Fact]
    public void Migrated_records_survive_a_round_trip_through_storage()
    {
        var result = RecordMigrations.Migrate(Target, [Record("Driver", """{"name":"Ada"}""")]);

        var stored = RecordMigrations.ReadMigrated(RecordMigrations.Serialize(result.Kept));

        Assert.Equal(result.Kept[0].Values["name"], Assert.Single(stored).Values["name"]);
    }
}
