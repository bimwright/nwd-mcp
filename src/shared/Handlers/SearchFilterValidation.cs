using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Host-free validation and normalization for Navisworks search filter objects shared by
/// <c>find_items</c> and <c>select_items_by_search</c>. Rejects unknown operators and empty
/// values for substring/prefix/suffix operators (prevents accidental match-all queries, rvt-mcp #77 parity).
/// Linked into the server so the tools refuse bad filters before anything is sent to Navisworks.
/// </summary>
public static class SearchFilterValidation
{
    private static readonly string[] Keys = { "category", "property", "operator", "value" };
    private const string ShapeMessage ="filtersJson must be one filter object or a non-empty array of filter objects.";

    /// <summary>
    /// The filter objects of <c>filters</c>: one object, or a non-empty array of objects, each one valid.
    /// Anything else would search with no condition at all, so it is an error.
    /// </summary>
    public static IReadOnlyList<JObject> ValidateAll(JToken? filters)
    {
        var objects = new List<JObject>();
        if (filters is JObject single)
            objects.Add(single);
        else if (filters is JArray array && array.Count > 0)
        {
            foreach (var item in array)
            {
                if (item is not JObject obj) throw new ArgumentException(ShapeMessage);
                objects.Add(obj);
            }
        }
        else
            throw new ArgumentException(ShapeMessage);

        foreach (var obj in objects) ValidateAndNormalize(obj);
        return objects;
    }

    public static (string Category, string Property, string Operator, string Value) ValidateAndNormalize(JToken? filter)
    {
        if (filter is not JObject obj)
            throw new ArgumentException("filter must be a JSON object.");

        foreach (var key in obj.Properties())
        {
            if (Array.IndexOf(Keys, key.Name) >= 0) continue;
            var near = Array.Find(Keys, k => string.Equals(k, key.Name, StringComparison.OrdinalIgnoreCase));
            throw new ArgumentException(near is not null
                ? $"unknown filter key '{key.Name}' (did you mean '{near}'?). Keys are {string.Join(", ", Keys)}."
                : $"unknown filter key '{key.Name}'. Keys are {string.Join(", ", Keys)}.");
        }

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
        {
            // Name the operator as the tool description spells it, not the internal lower-case form.
            var documented = normalizedOp switch { "startswith" => "startsWith", "endswith" => "endsWith", _ => normalizedOp };
            throw new ArgumentException($"value must be non-empty for operator '{documented}'.");
        }

        return (category, property, normalizedOp, value);
    }
}
