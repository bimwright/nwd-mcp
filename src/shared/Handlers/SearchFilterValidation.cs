using System;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Host-free validation and normalization for Navisworks search filter objects shared by
/// <c>find_items</c> and <c>select_items_by_search</c>. Rejects unknown operators and empty
/// values for substring/prefix/suffix operators (prevents accidental match-all queries, rvt-mcp #77 parity).
/// </summary>
public static class SearchFilterValidation
{
    public static (string Category, string Property, string Operator, string Value) ValidateAndNormalize(JToken? filter)
    {
        if (filter is not JObject obj)
            throw new ArgumentException("filter must be a JSON object.");

        var category = (string?)obj["category"] ?? "Item";
        var property = (string?)obj["property"] ?? "Name";
        var rawOp = (string?)obj["operator"] ?? "contains";
        var value = (string?)obj["value"] ?? "";

        var normalizedOp = rawOp.Trim().ToLowerInvariant() switch
        {
            "equals" or "=" => "equals",
            "contains" or "~" => "contains",
            "startswith" => "startswith",
            "endswith" => "endswith",
            _ => throw new ArgumentException(
                $"unknown operator '{rawOp}'. Use equals, contains, startsWith, endsWith.")
        };

        if (normalizedOp != "equals" && string.IsNullOrEmpty(value))
            throw new ArgumentException($"value must be non-empty for operator '{normalizedOp}'.");

        return (category, property, normalizedOp, value);
    }
}
