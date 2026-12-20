using System.Text.Json;
using Eisenberg.Data;
using Xunit;

namespace Eisenberg.Tests;

public class ModelDiffTests
{
    [Fact]
    public void A_diff_names_properties_that_appeared_or_disappeared()
    {
        var before = """{"types":[{"name":"Person","properties":[{"name":"email"},{"name":"phone"}]}]}""";
        var after = """{"types":[{"name":"Person","properties":[{"name":"email"},{"name":"city"}]},{"name":"Company","properties":[{"name":"vat"}]}]}""";

        var json = JsonSerializer.Serialize(ModelDiff.Compare(before, after));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Contains("Company", root.GetProperty("addedTypes").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("Person.city", root.GetProperty("addedProperties").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("Person.phone", root.GetProperty("removedProperties").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("Company.vat", root.GetProperty("addedProperties").EnumerateArray().Select(item => item.GetString()));
    }
}
