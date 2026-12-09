using System;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Handlers;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Host-free tests for <see cref="SearchFilterValidation"/> (rvt-mcp #77 empty-value match-all prevention)
/// and malformed <c>filtersJson</c> handling in <see cref="QueryTools.FindItems"/> and
/// <see cref="SelectionWriteTools.SelectItemsBySearch"/>.
/// </summary>
public sealed class SearchFilterValidationTests
{
    [Theory]
    [InlineData("contains")]
    [InlineData("CONTAINS")]
    [InlineData("~")]
    [InlineData("startsWith")]
    [InlineData("STARTSWITH")]
    [InlineData("endsWith")]
    [InlineData("ENDSWITH")]
    public void Empty_or_missing_value_is_rejected_for_non_equals_operators(string op)
    {
        var withEmpty = new JObject { ["operator"] = op, ["value"] = "" };
        var withoutValue = new JObject { ["operator"] = op };

        var ex1 = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(withEmpty));
        var ex2 = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(withoutValue));
        Assert.Contains("non-empty", ex1.Message);
        Assert.Contains("non-empty", ex2.Message);
    }

    [Fact]
    public void Default_contains_operator_rejects_empty_value()
    {
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(new JObject()));
        Assert.Contains("non-empty", ex.Message);
    }

    [Theory]
    [InlineData("equals")]
    [InlineData("EQUALS")]
    [InlineData("=")]
    public void Empty_value_is_allowed_for_equals_operator(string op)
    {
        var normalized = SearchFilterValidation.ValidateAndNormalize(new JObject
        {
            ["category"] = "Element",
            ["property"] = "Comments",
            ["operator"] = op,
            ["value"] = ""
        });

        Assert.Equal("Element", normalized.Category);
        Assert.Equal("Comments", normalized.Property);
        Assert.Equal("equals", normalized.Operator);
        Assert.Equal("", normalized.Value);
    }

    [Theory]
    [InlineData("equals", "equals")]
    [InlineData(" = ", "equals")]
    [InlineData("contains", "contains")]
    [InlineData("~", "contains")]
    [InlineData("startsWith", "startswith")]
    [InlineData("endsWith", "endswith")]
    public void Valid_operators_normalize_and_apply_defaults(string rawOp, string expectedOp)
    {
        var normalized = SearchFilterValidation.ValidateAndNormalize(new JObject
        {
            ["operator"] = rawOp,
            ["value"] = "Pipe"
        });

        Assert.Equal("Item", normalized.Category);
        Assert.Equal("Name", normalized.Property);
        Assert.Equal(expectedOp, normalized.Operator);
        Assert.Equal("Pipe", normalized.Value);
    }

    [Theory]
    [InlineData("regex")]
    [InlineData("!=")]
    [InlineData("")]
    [InlineData("   ")]
    public void Unknown_operator_is_rejected(string badOp)
    {
        var filter = new JObject { ["operator"] = badOp, ["value"] = "Pipe" };
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(filter));
        Assert.Contains("unknown operator", ex.Message);
    }

    [Fact]
    public void Non_object_filter_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(null));
        Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(new JArray()));
        Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(new JValue("Pipe")));
    }

    // T-04: the message printed the internal lower-case name ('startswith'), which is not how the docs spell it.
    [Theory]
    [InlineData("STARTSWITH", "'startsWith'")]
    [InlineData("endsWith", "'endsWith'")]
    [InlineData("~", "'contains'")]
    public void Empty_value_message_names_the_documented_operator(string op, string expected)
    {
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(new JObject { ["operator"] = op }));
        Assert.Contains($"value must be non-empty for operator {expected}", ex.Message);
    }

    // T-03: an unknown key was ignored, so {"Value":"Pipe"} became the default contains with an empty value
    // (refused for a confusing reason) and {"op":"equals",...} silently used contains.
    [Theory]
    [InlineData("""{"Value":"Pipe"}""", "unknown filter key 'Value' (did you mean 'value'?)")]
    [InlineData("""{"op":"equals","value":"Pipe"}""", "unknown filter key 'op'. Keys are category, property, operator, value.")]
    public void Unknown_filter_key_is_rejected(string json, string expected)
    {
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAndNormalize(JObject.Parse(json)));
        Assert.Contains(expected, ex.Message);
    }

    // T-02: a string, a list with non-objects, or an empty list used to search with no condition at all;
    // select_items_by_search then replaced the selection with nothing.
    [Theory]
    [InlineData("\"wall\"")]
    [InlineData("42")]
    [InlineData("[]")]
    [InlineData("[1, \"wall\"]")]
    [InlineData("[{\"value\":\"Pipe\"}, \"wall\"]")]
    public void ValidateAll_rejects_non_object_or_empty_filter_lists(string json)
    {
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAll(JToken.Parse(json)));
        Assert.Contains("filtersJson must be one filter object or a non-empty array of filter objects", ex.Message);
    }

    [Fact]
    public void ValidateAll_returns_every_filter_object()
    {
        Assert.Single(SearchFilterValidation.ValidateAll(JToken.Parse("""{"value":"Pipe"}""")));
        Assert.Equal(2, SearchFilterValidation.ValidateAll(JToken.Parse("""[{"value":"Pipe"},{"operator":"equals","value":""}]""")).Count);
    }

    [Fact]
    public void ValidateAll_checks_each_filter_object()
    {
        var ex = Assert.Throws<ArgumentException>(() => SearchFilterValidation.ValidateAll(JToken.Parse("""[{"value":"Pipe"},{"operator":"regex","value":"x"}]""")));
        Assert.Contains("unknown operator", ex.Message);
    }

    [Theory]
    [InlineData("\"wall\"")]
    [InlineData("[]")]
    [InlineData("[1, \"wall\"]")]
    public async Task Non_object_or_empty_filters_are_rejected_without_calling_plugin(string json)
    {
        using var plugin = new FakePlugin();
        var query = new QueryTools(plugin.Client);
        var selection = new SelectionWriteTools(plugin.Client);

        var findResult = JObject.Parse(await query.FindItems(json, 50, CancellationToken.None));
        var selectResult = JObject.Parse(await selection.SelectItemsBySearch(json, CancellationToken.None));

        foreach (var result in new[] { findResult, selectResult })
        {
            Assert.False(result.Value<bool>("ok"));
            Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
            Assert.Contains("non-empty array of filter objects", (string?)result["error"]?["message"]);
        }
        Assert.Empty(plugin.Received);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("[1, 2")]
    public async Task Invalid_filtersJson_returns_structured_invalid_argument_without_calling_plugin(string badJson)
    {
        using var plugin = new FakePlugin();
        var query = new QueryTools(plugin.Client);
        var selection = new SelectionWriteTools(plugin.Client);

        var findResult = JObject.Parse(await query.FindItems(badJson, 50, CancellationToken.None));
        var selectResult = JObject.Parse(await selection.SelectItemsBySearch(badJson, CancellationToken.None));

        Assert.False(findResult.Value<bool>("ok"));
        Assert.Equal("INVALID_ARGUMENT", (string?)findResult["error"]?["code"]);
        Assert.Contains("filtersJson must be valid JSON", (string?)findResult["error"]?["message"]);

        Assert.False(selectResult.Value<bool>("ok"));
        Assert.Equal("INVALID_ARGUMENT", (string?)selectResult["error"]?["code"]);
        Assert.Contains("filtersJson must be valid JSON", (string?)selectResult["error"]?["message"]);

        Assert.Empty(plugin.Received);
    }
}
