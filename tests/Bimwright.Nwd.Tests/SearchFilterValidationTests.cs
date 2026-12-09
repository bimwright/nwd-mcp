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
