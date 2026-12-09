using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bimwright.Nwd.Shared.Infrastructure;

/// <summary>
/// Host-free form of an item id: "&lt;model&gt;:" is a model root, "&lt;model&gt;:&lt;child&gt;[:&lt;child&gt;...]" a
/// descendant, each part a model or child index written as 0 or a number without a leading zero, sign or spaces.
/// </summary>
public static class ModelItemId
{
    public static bool TryParse(string? id, out int[] path)
    {
        path = Array.Empty<int>();
        if (string.IsNullOrEmpty(id)) return false;
        var parts = id!.Split(':');
        if (parts.Length < 2) return false;
        // "N:" is a model root: its one empty part ends the id. Anywhere else an empty part is malformed.
        var count = parts.Length == 2 && parts[1].Length == 0 ? 1 : parts.Length;
        var result = new int[count];
        for (var i = 0; i < count; i++)
            if (!TryIndex(parts[i], out result[i])) return false;
        path = result;
        return true;
    }

    public static string Malformed(string? id)
        => $"item id '{id}' is malformed; expected <model>:<child>:... (a model root is '0:').";

    /// <summary>The message for the first malformed id, or null when every id is well formed.</summary>
    public static string? FirstMalformed(IEnumerable<string?> ids)
    {
        foreach (var id in ids)
            if (!TryParse(id, out _)) return Malformed(id);
        return null;
    }

    private static bool TryIndex(string text, out int value)
    {
        value = 0;
        if (text.Length == 0 || (text.Length > 1 && text[0] == '0')) return false;
        foreach (var c in text)
            if (c < '0' || c > '9') return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
