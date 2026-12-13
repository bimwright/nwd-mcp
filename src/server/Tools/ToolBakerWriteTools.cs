using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Bake;
using Bimwright.Nwd.Server.Handlers;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class ToolBakerWriteTools
{
    private readonly PluginClient _client;
    private readonly NwdMcpConfig _config;
    private readonly TimeProvider _clock;

    public ToolBakerWriteTools(PluginClient client, NwdMcpConfig config, TimeProvider? clock = null)
    {
        _client = client;
        _config = config;
        _clock = clock ?? TimeProvider.System;
    }

    [McpServerTool(Name = "nwd_run_baked_tool", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Run a registered baked tool by name with parameters. A baked tool can change the open document like any write tool; check its description in nwd_list_baked_tools first. output=file writes the full result to a local same-machine file (%LOCALAPPDATA%\\Bimwright\\nwd-mcp\\spill, kept 36 h by default) and returns its path, schema and a preview.")]
    public async Task<string> RunBakedTool(string name, string paramsJson, string output = "inline", CancellationToken ct = default)
    {
        if (!_config.EnableToolBaker)
            return ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session.");
        if (_config.ReadOnly)
            return ErrorJson("READ_ONLY", "nwd_run_baked_tool is disabled in read-only mode.");

        var invalidOutput = ResponseBudget.InvalidOutput(output);
        if (invalidOutput != null)
            return invalidOutput;

        JObject parsed;
        try
        {
            parsed = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
        }
        catch (JsonException ex)
        {
            return ErrorJson("INVALID_ARGUMENT", "paramsJson must be a JSON object: " + ex.Message);
        }

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        var record = db.GetRegistryRecord(name);
        if (record == null)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = "INVALID_ARGUMENT", message = "baked tool not found: " + name } }, Formatting.None);
        }

        try
        {
            var data = await _client.SendAsync("run_baked_tool", new { name, @params = parsed, tool_record = JObject.FromObject(record) }, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = ex.Code, message = ex.Message } }, Formatting.None);
        }
    }

    [McpServerTool(Name = "nwd_accept_bake_suggestion", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Accept a suggested workflow to compile it into a verified baked tool. Marks the suggestion accepted, so it leaves nwd_list_bake_suggestions for good and cannot be accepted or dismissed again; no tool undoes this. A name an existing baked tool already uses is refused.")]
    public async Task<string> AcceptBakeSuggestion(string suggestionId, string desiredName, CancellationToken ct)
    {
        if (!_config.EnableToolBaker)
            return ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session.");
        if (!_config.EnableAdaptiveBake)
            return ErrorJson("ADAPTIVE_BAKE_DISABLED", "Adaptive bake is disabled for this session.");
        if (_config.ReadOnly)
            return ErrorJson("READ_ONLY", "nwd_accept_bake_suggestion is disabled in read-only mode.");

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        return await AcceptBakeSuggestionHandler.HandleAsync(
            db,
            suggestionId,
            desiredName,
            outputChoice: "mcp_only",
            paramsSchema: null,
            pluginApply: async request =>
            {
                var data = await _client.SendAsync("apply_bake", request, ct);
                return data as JObject ?? new JObject();
            });
    }

    [McpServerTool(Name = "nwd_dismiss_bake_suggestion", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false), Description("Snooze an active bake suggestion for 30 days, removing it from nwd_list_bake_suggestions until then.")]
    public Task<string> DismissBakeSuggestion(string suggestionId, CancellationToken ct)
    {
        if (!_config.EnableToolBaker)
            return Task.FromResult(ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session."));
        if (!_config.EnableAdaptiveBake)
            return Task.FromResult(ErrorJson("ADAPTIVE_BAKE_DISABLED", "Adaptive bake is disabled for this session."));
        if (_config.ReadOnly)
            return Task.FromResult(ErrorJson("READ_ONLY", "nwd_dismiss_bake_suggestion is disabled in read-only mode."));

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        return Task.FromResult(DismissBakeSuggestionHandler.Handle(db, suggestionId, "snooze_30d", _clock.GetUtcNow()));
    }

    private static string ErrorJson(string code, string message)
        => JsonConvert.SerializeObject(new { ok = false, error = new { code, message } }, Formatting.None);
}
