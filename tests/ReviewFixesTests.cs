using System.Globalization;
using Eisenberg.Data;
using Eisenberg.Worker.Documents;
using Xunit;

namespace Eisenberg.Tests;

public class ReviewFixesTests
{
    private const string Model = """
    {
      "types": [
        { "name": "Vehicle", "properties": [
          { "name": "power", "kind": "number", "required": true, "controls": [] },
          { "name": "registered", "kind": "date", "required": false, "controls": [] }
        ] },
        { "name": "Vehicle", "properties": [] },
        { "name": "Car", "subclassOf": "Vehicle", "properties": [ { "name": "doors", "kind": "number", "controls": [] } ] },
        { "name": "", "properties": [] }
      ]
    }
    """;

    [Theory]
    [InlineData("pl-PL")]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void Numbers_and_dates_are_checked_the_same_in_every_server_culture(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var runtime = FormRuntime.Parse(Model, []);
            Assert.Empty(runtime.Problems("Vehicle", null, new Dictionary<string, string?> { ["power"] = "12.5", ["registered"] = "2024-03-01" }));
            Assert.Empty(runtime.Problems("Vehicle", null, new Dictionary<string, string?> { ["power"] = "12,5", ["registered"] = "01.03.2024" }));
            Assert.Single(runtime.Problems("Vehicle", null, new Dictionary<string, string?> { ["power"] = "twelve" }));
            Assert.Single(runtime.Problems("Vehicle", null, new Dictionary<string, string?> { ["power"] = "1", ["registered"] = "soon" }));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Types_keep_the_model_order_and_skip_repeated_and_nameless_types()
    {
        var runtime = FormRuntime.Parse(Model, []);

        Assert.Equal(["Vehicle", "Car"], runtime.Types.Select(type => type.Name));
        Assert.Equal(["power", "registered", "doors"], runtime.PropertiesOf("Car", null).Select(property => property.Name));
    }

    [Fact]
    public void A_broken_model_reads_as_a_model_with_no_types()
    {
        Assert.Empty(FormRuntime.Parse("""{"types":"none"}""", []).Types);
        Assert.Empty(FormRuntime.Parse("""[]""", []).Types);
    }

    [Fact]
    public void Every_fragment_of_a_file_gets_its_own_stable_point_id()
    {
        var file = Guid.NewGuid();
        var ids = Enumerable.Range(0, 500).Select(index => DocumentIndex.PointId(file, index)).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(DocumentIndex.PointId(file, 7), DocumentIndex.PointId(file, 7));
        Assert.NotEqual(DocumentIndex.PointId(file, 0), DocumentIndex.PointId(Guid.NewGuid(), 0));
    }

    [Fact]
    public void Segments_come_from_the_reading_and_empty_ones_are_left_out()
    {
        var reading = """{"text":"all","segments":[{"page":1,"text":"first","location":"D(1,0,0)"},{"page":2,"text":"  "},{"page":3,"text":"third","location":null}]}""";

        var segments = DocumentIndex.Segments(reading);

        Assert.Equal([(1, "first"), (3, "third")], segments.Select(segment => (segment.Page, segment.Text)));
        Assert.Equal("\"D(1,0,0)\"", segments[0].Location);
        Assert.Null(segments[1].Location);
        Assert.Equal([(0, "plain words")], DocumentIndex.Segments("plain words").Select(segment => (segment.Page, segment.Text)));
        Assert.Empty(DocumentIndex.Segments(""));
    }

    [Fact]
    public void A_content_understanding_result_becomes_a_reading_with_pages_and_places()
    {
        var result = """
        {"status":"Succeeded","result":{"contents":[{"markdown":"# Policy\nOwner: Ada","pages":[
          {"pageNumber":1,"words":[{"content":"Owner:","source":"D(1,1,1,2,1,2,2,1,2)"},{"content":"Ada"}]},
          {"pageNumber":2,"words":[]}
        ]}]}}
        """;

        var reading = FileUploadedConsumer.ToReading(result);
        var segments = DocumentIndex.Segments(reading);

        Assert.Contains("Owner: Ada", reading);
        Assert.Single(segments);
        Assert.Equal(1, segments[0].Page);
        Assert.Equal("Owner: Ada", segments[0].Text);
        Assert.Contains("D(1,1,1,2,1,2,2,1,2)", segments[0].Location);
    }

    [Fact]
    public async Task Stored_names_must_be_plain_relative_paths()
    {
        // The name is checked before Blob Storage is contacted, so no account is needed here.
        await Assert.ThrowsAsync<ArgumentException>(() => StoredFiles.SaveAsync("UseDevelopmentStorage=true", "../escape.txt", new MemoryStream([1])));
        await Assert.ThrowsAsync<ArgumentException>(() => StoredFiles.SaveAsync("UseDevelopmentStorage=true", "runs//0001.json", new MemoryStream([1])));
    }

    [Fact]
    public async Task Only_blob_locations_are_opened()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => StoredFiles.OpenReadAsync("UseDevelopmentStorage=true", "C:/data/files/escape.txt"));
    }
}
