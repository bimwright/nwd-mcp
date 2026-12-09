using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Infrastructure;

/// <summary>
/// Host-free split of requested item ids into the items they resolve to (each id once, in request order) and
/// the ids that resolved to nothing, so a handler can report both instead of a count that hides either.
/// </summary>
public static class ItemIdResolution
{
    public static (List<T> Found, JArray NotFound) Resolve<T>(JArray ids, Func<string, T?> resolve) where T : class
    {
        var found = new List<T>();
        var notFound = new JArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in ids)
        {
            var id = token?.Value<string>();
            if (string.IsNullOrEmpty(id) || !seen.Add(id!)) continue;
            var item = resolve(id!);
            if (item is null) notFound.Add(id);
            else found.Add(item);
        }
        return (found, notFound);
    }
}
