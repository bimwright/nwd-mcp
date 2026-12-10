using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Handlers;
using Bimwright.Nwd.Shared.Infrastructure;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class QueryTools
{
    private readonly PluginClient _client;
    private readonly ReleaseUpdateCheck _updates;
    public QueryTools(PluginClient client) : this(client, new ReleaseUpdateCheck()) { }
    internal QueryTools(PluginClient client, ReleaseUpdateCheck updates)
    { _client = client; _updates = updates; }

    [McpServerTool(Name = "nwd_get_document_info", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get the active Navisworks document title, path, and model count.")]
    public Task<string> GetDocumentInfo(CancellationToken ct) => Call("get_document_info", new JObject(), ct);

    [McpServerTool(Name = "nwd_get_model_statistics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get item count, model count, and current selection count.")]
    public Task<string> GetModelStatistics(CancellationToken ct) => Call("get_model_statistics", new JObject(), ct);

    [McpServerTool(Name = "nwd_get_model_tree", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get a bounded model tree. maxDepth limits levels, maxItems caps nodes; truncated says the tree was cut (max_items or deadline). output=file writes the full result to a local same-machine file (%LOCALAPPDATA%\\Bimwright\\nwd-mcp\\spill, kept 36 h by default) and returns its path, schema and a preview.")]
    public Task<string> GetModelTree(int maxDepth = 2, int maxItems = 500, string output = "inline", CancellationToken ct = default)
    {
        var invalid = ResponseBudget.InvalidOutput(output);
        if (invalid != null)
            return Task.FromResult(invalid);
        if (InvalidLimits(maxItems, maxDepth) is { } badLimits)
            return Task.FromResult(badLimits);
        return Call("get_model_tree", new JObject { ["max_depth"] = maxDepth, ["max_items"] = maxItems }, ct);
    }

    [McpServerTool(Name = "nwd_get_item_properties", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get property categories for a single item by id. Each value is text: the display string Navisworks shows, or type:value for other values, such as Boolean:False.")]
    public Task<string> GetItemProperties(string itemId, CancellationToken ct)
        => ModelItemId.FirstMalformed(new[] { itemId }) is { } malformed
            ? Task.FromResult(InvalidArgument(malformed))
            : Call("get_item_properties", new JObject { ["item_id"] = itemId }, ct);

    [McpServerTool(Name = "nwd_batch_get_properties", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get properties for many item ids (capped by maxItems; truncated says so); values are text as in nwd_get_item_properties, and not_found lists ids that match no item. output=file writes the full result to a local same-machine file (%LOCALAPPDATA%\\Bimwright\\nwd-mcp\\spill, kept 36 h by default) and returns its path, schema and a preview.")]
    public Task<string> BatchGetProperties(string[] itemIds, int maxItems = 200, string output = "inline", CancellationToken ct = default)
    {
        var invalid = ResponseBudget.InvalidOutput(output);
        if (invalid != null)
            return Task.FromResult(invalid);
        if (InvalidLimits(maxItems) is { } badLimits)
            return Task.FromResult(badLimits);
        if (ModelItemId.FirstMalformed(itemIds) is { } malformed)
            return Task.FromResult(InvalidArgument(malformed));
        return Call("batch_get_properties", new JObject { ["item_ids"] = new JArray(itemIds), ["max_items"] = maxItems }, ct);
    }

    [McpServerTool(Name = "nwd_find_items", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Find items with the Navisworks search engine. filtersJson is one filter or an array: {category (default Item), property (default Name), operator equals|contains|startsWith|endsWith (case-insensitive except equals), value}. Returns the top-most matching items only; children of a match are not listed. Use nwd_find_items_by_name to list every item whose name matches. truncated says the list was cut (max_items or deadline).")]
    public Task<string> FindItems(string filtersJson, int maxItems = 500, CancellationToken ct = default)
    {
        if (InvalidLimits(maxItems) is { } badLimits)
            return Task.FromResult(badLimits);
        if (string.IsNullOrWhiteSpace(filtersJson))
            return Task.FromResult(JsonConvert.SerializeObject(
                new { ok = false, error = new { code = "INVALID_ARGUMENT", message = "filtersJson must be valid JSON." } },
                Formatting.None));
        JToken filters;
        try
        {
            filters = JToken.Parse(filtersJson);
        }
        catch (JsonException ex)
        {
            return Task.FromResult(JsonConvert.SerializeObject(
                new { ok = false, error = new { code = "INVALID_ARGUMENT", message = "filtersJson must be valid JSON: " + ex.Message } },
                Formatting.None));
        }
        try { SearchFilterValidation.ValidateAll(filters); }
        catch (ArgumentException ex)
        {
            return Task.FromResult(JsonConvert.SerializeObject(
                new { ok = false, error = new { code = "INVALID_ARGUMENT", message = ex.Message } }, Formatting.None));
        }
        return Call("find_items", new JObject { ["filters"] = filters, ["max_items"] = maxItems }, ct);
    }

    [McpServerTool(Name = "nwd_find_items_by_name", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Find every item (at any depth) whose display name contains, or with exact=true equals, a string, case-insensitive. truncated says more matches exist (max_items) or time ran out (deadline). output=file writes the full result to a local same-machine file (%LOCALAPPDATA%\\Bimwright\\nwd-mcp\\spill, kept 36 h by default) and returns its path, schema and a preview.")]
    public Task<string> FindItemsByName(string name, bool exact = false, int maxItems = 500, string output = "inline", CancellationToken ct = default)
    {
        var invalid = ResponseBudget.InvalidOutput(output);
        if (invalid != null)
            return Task.FromResult(invalid);
        if (InvalidLimits(maxItems) is { } badLimits)
            return Task.FromResult(badLimits);
        return Call("find_items_by_name", new JObject { ["name"] = name, ["exact"] = exact, ["max_items"] = maxItems }, ct);
    }

    [McpServerTool(Name = "nwd_health_check", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true),
     Description("At session start select the intended target, then call nwd_health_check(check_updates=true) once. Routine calls stay offline by default; if network access is unavailable or disallowed, keep the offline default. not_checked/unknown, missing evidence or a failed lookup never means up to date. Probes host/document state and loaded server/plugin versions, build ids and alignment. Inspect both update.components and report update.notification code/message according to agent_action. UPDATE_CHECK_UNAVAILABLE describes the external lookup_reason, not a local identity fault; no installation authorization is requested. LOCAL_VERSION_AHEAD is informational; a review warning does not mean a new version exists. Preserve protected_components and explain protected_component_reasons; unobserved_components require connection/runtime observation, not a warning about a known loaded build. Follow update_guidance.mode: only prepare_update, with bundle_update_proposal_allowed=true, proposes the release ZIP, contains installation steps and needs installation authorization (reuse existing permission). Other modes contain only check/review steps. No plugin returns server identity with ok:false and host_connected:false; either one is not a successful host connection. Matching revisions do not verify artifact bytes, compatibility or publisher trust; never downgrade an ahead_of_release component or automatically replace a development build. After reconnect, compare fresh initialize serverInfo and tools/list runtime metadata/schema/annotations with client_verification; the server cannot prove client cache refresh. The host probe uses the UI thread; while Navisworks is busy it answers without it, with host_busy=true and busy_reason (modal_dialog or ui_thread_busy); after HOST_BUSY check this before sending the command again. Read-only; never downloads packages, installs, saves documents or restarts processes.")]
    public async Task<string> HealthCheck(CancellationToken ct = default, bool check_updates = false)
    {
        JObject data;
        var connected = false;
        try
        {
            data = await _client.SendAsync("health_check", new JObject(), ct) as JObject
                ?? throw new NwdGatewayException("API_ERROR", "The plugin returned an invalid health response.");
            connected = true;
        }
        catch (NwdGatewayException ex)
        {
            ct.ThrowIfCancellationRequested();
            data = new JObject { ["ok"] = false, ["error"] = new JObject { ["code"] = ex.Code, ["message"] = ex.Message } };
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Net.Sockets.SocketException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            data = new JObject { ["ok"] = false, ["error"] = new JObject
                { ["code"] = "TARGET_UNAVAILABLE", ["message"] = "Health probe failed: " + ex.Message } };
        }
        var gateway = _client.GatewayIdentity;
        var plugin = connected ? data["setup_plugin"] as JObject : null;
        HealthRuntimeInfo.Enrich(data, gateway, connected);
        data["update"] = check_updates
            ? await _updates.CheckAsync(gateway, plugin, ct)
            : ReleaseUpdateCheck.NotChecked(gateway, plugin);
        data["update_guidance"] = HealthRuntimeInfo.UpdateGuidance((JObject)data["update"]!);
        // FC-TGT-07: reported only when detected, so a normal health response is unchanged.
        if (_client.SandboxJson() is { } sandbox) data["sandbox"] = sandbox;
        return JsonConvert.SerializeObject(data, Formatting.None);
    }

    // A limit below 1 item used to return an empty result that read as "nothing matched".
    private static string? InvalidLimits(int maxItems, int maxDepth = 0)
    {
        var message = maxItems < 1 ? $"maxItems must be at least 1 (got {maxItems})."
            : maxDepth < 0 ? $"maxDepth must be 0 or more (got {maxDepth})."
            : null;
        return message is null ? null : InvalidArgument(message);
    }

    private static string InvalidArgument(string message) => JsonConvert.SerializeObject(
        new { ok = false, error = new { code = "INVALID_ARGUMENT", message } }, Formatting.None);

    private async Task<string> Call(string command, JObject p, CancellationToken ct)
    {
        try
        {
            var data = await _client.SendAsync(command, p, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = ex.Code, message = ex.Message } }, Formatting.None);
        }
    }
}
