using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// T-09: the resolver skipped empty parts and int.TryParse took spaces and signs, so "0::3", " 0:6" and "+0:6"
// named real items and "0" named a model root. Ids now follow one form: "<model>:" or "<model>:<child>[:<child>...]".
public sealed class ModelItemIdTests
{
    [Theory]
    [InlineData("0:", new[] { 0 })]
    [InlineData("12:", new[] { 12 })]
    [InlineData("0:6:3", new[] { 0, 6, 3 })]
    [InlineData("1:0", new[] { 1, 0 })]
    [InlineData("0:10:0", new[] { 0, 10, 0 })]
    public void Well_formed_ids_parse_to_model_and_child_indexes(string id, int[] path)
    {
        Assert.True(ModelItemId.TryParse(id, out var parsed));
        Assert.Equal(path, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData(":")]
    [InlineData("0::3")]
    [InlineData("0:6:")]
    [InlineData(" 0:6")]
    [InlineData("0: 6")]
    [InlineData("+0:6")]
    [InlineData("-1:")]
    [InlineData("0:-1")]
    [InlineData("01:")]
    [InlineData("0:06")]
    [InlineData("0:a")]
    [InlineData("99999999999:")]
    public void Malformed_ids_do_not_parse(string id)
    {
        Assert.False(ModelItemId.TryParse(id, out _));
    }

    [Fact]
    public void Malformed_message_shows_the_expected_form()
    {
        Assert.Equal("item id '0' is malformed; expected <model>:<child>:... (a model root is '0:').",
            ModelItemId.Malformed("0"));
    }

    [Fact]
    public async Task Tools_refuse_a_malformed_item_id_without_calling_the_plugin()
    {
        using var plugin = new FakePlugin();
        var query = new QueryTools(plugin.Client);

        var results = new[]
        {
            await query.GetItemProperties("0", default),
            await query.BatchGetProperties(new[] { "0:1", "0::3" }),
            await new VisibilityWriteTools(plugin.Client).HideItems(new[] { "0:1", "+0:2" }),
        };

        Assert.Equal(new[] { "0", "0::3", "+0:2" }, results.Select(r =>
        {
            var error = JObject.Parse(r)["error"]!;
            Assert.Equal("INVALID_ARGUMENT", (string?)error["code"]);
            return ((string)error["message"]!).Split('\'')[1];
        }).ToArray());
        Assert.Empty(plugin.Received);
    }
}
