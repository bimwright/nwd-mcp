using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// T-05: maxItems 0 or below returned an empty result that looked like "nothing matched", and a negative maxDepth
// was sent on; both are refused before anything reaches Navisworks.
public sealed class QueryLimitTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task MaxItems_below_one_is_rejected_without_calling_plugin(int maxItems)
    {
        using var plugin = new FakePlugin();
        var query = new QueryTools(plugin.Client);

        var results = new[]
        {
            await query.GetModelTree(2, maxItems),
            await query.BatchGetProperties(new[] { "0:" }, maxItems),
            await query.FindItems("""{"value":"Pipe"}""", maxItems),
            await query.FindItemsByName("Pipe", false, maxItems),
        };

        foreach (var text in results)
        {
            var result = JObject.Parse(text);
            Assert.False(result.Value<bool>("ok"));
            Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
            Assert.Contains($"maxItems must be at least 1 (got {maxItems})", (string?)result["error"]?["message"]);
        }
        Assert.Empty(plugin.Received);
    }

    [Fact]
    public async Task Negative_maxDepth_is_rejected_without_calling_plugin()
    {
        using var plugin = new FakePlugin();

        var result = JObject.Parse(await new QueryTools(plugin.Client).GetModelTree(-1, 500));

        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("maxDepth must be 0 or more (got -1)", (string?)result["error"]?["message"]);
        Assert.Empty(plugin.Received);
    }

    [Fact]
    public async Task Limits_of_one_and_depth_zero_are_sent()
    {
        using var plugin = new FakePlugin();
        var query = new QueryTools(plugin.Client);

        await query.GetModelTree(0, 1);
        await query.FindItemsByName("Pipe", false, 1);

        var received = plugin.Received.ToArray();
        Assert.Equal(new[] { "get_model_tree", "find_items_by_name" }, received.Select(e => e.Command).ToArray());
        Assert.Equal(0, (int?)received[0].Params["max_depth"]);
        Assert.Equal(1, (int?)received[1].Params["max_items"]);
    }
}
