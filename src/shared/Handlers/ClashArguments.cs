using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Bimwright.Nwd.Shared.Infrastructure;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Argument rules for the Clash Detective tools. No Navisworks API: the server checks a call before it is sent and
/// the plug-in checks it again, so both give the same INVALID_ARGUMENT message.
/// </summary>
public static class ClashArguments
{
    /// <summary>Clash result statuses in Navisworks order, as the tools spell them.</summary>
    public static readonly string[] ResultStatuses = { "new", "active", "reviewed", "approved", "resolved" };

    /// <summary>Clash test types the tools create, as nwd_list_clash_tests spells them.</summary>
    public static readonly string[] TestTypes = { "hard", "hardconservative", "clearance", "duplicate" };

    public const double DefaultToleranceMm = 1;
    public const double MaxToleranceMm = 10000;
    public const int DefaultMaxResults = 100;
    public const int MaxResultsLimit = 1000;
    public const int MaxUpdateIds = 500;
    public const int MaxTextLength = 2000;

    /// <summary>The canonical status for <paramref name="value"/> (case-insensitive), or null when it is not one.</summary>
    public static string? CanonicalStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value!.Trim();
        return ResultStatuses.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Null when the results query is valid, otherwise the error message.</summary>
    public static string? ValidateResultsQuery(string? testId, IReadOnlyList<string>? statuses, int maxItems, int offset)
    {
        if (string.IsNullOrWhiteSpace(testId)) return "testId must not be blank.";
        if (maxItems < 1 || maxItems > MaxResultsLimit) return $"maxItems must be between 1 and {MaxResultsLimit}.";
        if (offset < 0) return "offset must not be negative.";
        return ValidateStatuses(statuses);
    }

    /// <summary>The canonical type for <paramref name="value"/> (hard when omitted), or null when it is not one.</summary>
    public static string? CanonicalType(string? value)
        => value is null ? "hard" : TestTypes.FirstOrDefault(t => string.Equals(t, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Null when the new test is valid, otherwise the error message.</summary>
    public static string? ValidateCreate(string? name, IReadOnlyList<string>? selectionA, IReadOnlyList<string>? selectionB,
        string? type, double? toleranceMm)
    {
        if (string.IsNullOrWhiteSpace(name)) return "name must not be blank.";
        foreach (var (label, entries) in new[] { ("selectionA", selectionA), ("selectionB", selectionB) })
        {
            if (entries is null || entries.Count == 0) return $"{label} must list at least one set or item id.";
            if (entries.Any(string.IsNullOrWhiteSpace)) return $"{label} must not contain blank entries.";
            if (entries.Select(e => ModelItemId.TryParse(e, out _)).Distinct().Count() > 1)
                return $"{label} mixes saved sets and item ids; use one kind per side.";
        }
        var canonical = CanonicalType(type);
        if (canonical is null) return "type must be one of: " + string.Join(", ", TestTypes) + ".";
        if (toleranceMm is { } t && !(t >= 0 && t <= MaxToleranceMm)) return $"toleranceMm must be a number from 0 to {MaxToleranceMm}.";
        if (canonical == "clearance" && !(toleranceMm > 0))
            return "A clearance test needs toleranceMm above 0: the gap to keep between the two sides.";
        return null;
    }

    /// <summary>Null when the update is valid, otherwise the error message.</summary>
    public static string? ValidateUpdate(string? testId, IReadOnlyList<string>? resultIds, string? status,
        string? assignedTo, string? comment)
    {
        if (string.IsNullOrWhiteSpace(testId)) return "testId must not be blank.";
        if (resultIds is null || resultIds.Count == 0) return "resultIds must list at least one result id.";
        if (resultIds.Count > MaxUpdateIds) return $"resultIds lists more than {MaxUpdateIds} ids; split the update.";
        if (resultIds.Any(string.IsNullOrWhiteSpace)) return "resultIds must not contain blank ids.";
        if (status is null && assignedTo is null && comment is null)
            return "Give at least one of status, assignedTo or comment.";
        if (status is not null && CanonicalStatus(status) is null)
            return "status must be one of: " + string.Join(", ", ResultStatuses) + ".";
        if (comment is not null && string.IsNullOrWhiteSpace(comment)) return "comment must not be blank.";
        foreach (var (name, text) in new[] { ("assignedTo", assignedTo), ("comment", comment) })
            if (text is not null && text.Length > MaxTextLength) return $"{name} is longer than {MaxTextLength} characters.";
        return null;
    }

    private static string? ValidateStatuses(IReadOnlyList<string>? statuses)
    {
        if (statuses is null) return null;
        foreach (var s in statuses)
            if (CanonicalStatus(s) is null)
                return "statuses must contain only: " + string.Join(", ", ResultStatuses) + ".";
        return null;
    }
}

/// <summary>Reads what a clash result says about an item from Navisworks text. No Navisworks API, so it has unit tests.</summary>
public static class ClashItemText
{
    /// <summary>The Revit element id in a property value ("Int32:41036587" or "41036587"), or null.</summary>
    public static long? ElementId(string? value)
    {
        if (value is null) return null;
        return long.TryParse(value.Substring(value.IndexOf(':') + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id : null;
    }

    /// <summary>The file of a Revit link node, named "file.rvt : instance : location name".</summary>
    public static string? LinkFile(string? linkName)
    {
        if (string.IsNullOrWhiteSpace(linkName)) return null;
        var end = linkName!.IndexOf(" : ", StringComparison.Ordinal);
        return end < 0 ? linkName : linkName.Substring(0, end);
    }
}
