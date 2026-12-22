using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Bake;
using Bimwright.Nwd.Server.Handlers;
using Bimwright.Nwd.Shared.Security;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class ToolBakerTools
{
    private readonly NwdMcpConfig _config;
    private readonly TimeProvider _clock;

    public ToolBakerTools(NwdMcpConfig config, TimeProvider? clock = null)
    {
        _config = config;
        _clock = clock ?? TimeProvider.System;
    }

    [McpServerTool(Name = "nwd_list_baked_tools", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("List all verified, compiled, and registered baked Navisworks tools.")]
    public string ListBakedTools()
    {
        if (!_config.EnableToolBaker)
            return ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session.");

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        var tools = db.ReadRegistryRecords()
            .Select(record => new
            {
                name = record.Name,
                description = record.Description,
                source = record.Source,
                handler_tool = record.HandlerTool,
                usage_count = record.UsageCount,
                created_at = record.CreatedAt
            })
            .ToArray();
        return JsonConvert.SerializeObject(new { tools }, Formatting.None);
    }

    [McpServerTool(Name = "nwd_list_bake_suggestions", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("List active ToolBaker suggestions from the local bake store. This version does not record tool usage yet, so it creates no new suggestions; the list holds only suggestions already in the store.")]
    public string ListBakeSuggestions()
    {
        if (!_config.EnableToolBaker)
            return ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session.");
        if (!_config.EnableAdaptiveBake)
            return ErrorJson("ADAPTIVE_BAKE_DISABLED", "Adaptive bake is disabled for this session.");

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        return ListBakeSuggestionsHandler.Handle(db, _clock.GetUtcNow());
    }

    [McpServerTool(Name = "nwd_create_bake_issue_draft", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Create a GitHub issue draft for a ToolBaker suggestion without submitting it.")]
    public string CreateBakeIssueDraft([Description("Suggestion id from nwd_list_bake_suggestions.")] string id)
    {
        if (!_config.EnableToolBaker)
            return ErrorJson("TOOLBAKER_DISABLED", "ToolBaker is disabled for this session.");
        if (!_config.EnableAdaptiveBake)
            return ErrorJson("ADAPTIVE_BAKE_DISABLED", "Adaptive bake is disabled for this session.");

        BakePaths.EnsureDir(_config);
        using var db = new BakeDb(BakePaths.Db(_config));
        db.Migrate();
        var suggestion = db.GetSuggestion(id);
        if (suggestion == null)
        {
            return JsonConvert.SerializeObject(new { ok = false, error_code = "not_found", message = "Bake suggestion was not found." });
        }

        var title = "[ToolBaker] " + (suggestion.Title != null
            ? BakeRedactor.RedactIssueText(suggestion.Title)
            : suggestion.Id);
        var description = suggestion.Description != null
            ? BakeRedactor.RedactIssueText(suggestion.Description)
            : "Repeated Navisworks workflow detected.";
        var payloadJson = BakeRedactor.RedactIssueText(suggestion.PayloadJson ?? "{}");
        var body = string.Join("\n", new[]
        {
            "## Summary",
            description,
            "",
            "## Suggestion",
            "- id: `" + suggestion.Id + "`",
            "- source: `" + suggestion.Source + "`",
            "- score: `" + suggestion.Score.ToString(CultureInfo.InvariantCulture) + "`",
            "",
            "## Payload",
            "```json",
            payloadJson,
            "```"
        });

        return JsonConvert.SerializeObject(new
        {
            ok = true,
            issue = new { title, body }
        }, Formatting.None);
    }

    private static string ErrorJson(string code, string message)
        => JsonConvert.SerializeObject(new { ok = false, error = new { code, message } }, Formatting.None);
}
