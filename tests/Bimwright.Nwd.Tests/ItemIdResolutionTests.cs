using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// T-08a: hide_items counted an id given twice as two hidden items; T-07: ids that resolved to nothing were
// dropped without a word.
public sealed class ItemIdResolutionTests
{
    private static readonly Dictionary<string, object> Items = new() { ["0:1"] = new object(), ["0:2"] = new object() };

    [Fact]
    public void An_id_given_twice_is_resolved_once()
    {
        var (found, notFound) = ItemIdResolution.Resolve(new JArray("0:1", "0:1", "0:2"), id => Items.GetValueOrDefault(id));

        Assert.Equal(new[] { Items["0:1"], Items["0:2"] }, found);
        Assert.Empty(notFound);
    }

    [Fact]
    public void Ids_that_resolve_to_nothing_are_reported_once_in_request_order()
    {
        var (found, notFound) = ItemIdResolution.Resolve(new JArray("9:9", "0:1", "8:8", "9:9", ""), id => Items.GetValueOrDefault(id));

        Assert.Single(found);
        Assert.Equal(new[] { "9:9", "8:8" }, notFound.Select(t => (string)t!).ToArray());
    }
}
