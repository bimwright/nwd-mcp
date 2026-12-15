using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Whether nwd_execute_search_set changes the current selection, and whether its reply reports read-only.
/// Selecting replaces only the transient UI selection, which read-only mode allows (docs/safety.md, like
/// nwd_select_items_by_search; family contract D11, owner decision 2026-11-16). A read-only connection
/// therefore still selects and only reports ReadOnlyEnforced. An older gateway that sends
/// read_only_enforced=true still turns selecting off.
/// </summary>
public static class SearchSetSelectPolicy
{
    public static (bool Select, bool ReadOnlyEnforced) Decide(JObject p, bool connectionReadOnly)
    {
        var legacyFlag = (bool?)p["read_only_enforced"] ?? false;
        return (((bool?)p["select"] ?? false) && !legacyFlag, legacyFlag || connectionReadOnly);
    }
}
