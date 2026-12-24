using System.Globalization;
using System.Reflection;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Bake;
using Bimwright.Nwd.Server.Handlers;
using Bimwright.Nwd.Server.Tools;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

[Collection("Process environment")]
public sealed class BakeLifecycleTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "nwd-lifecycle-" + Guid.NewGuid().ToString("N"));
    private NwdMcpConfig Config => new() { BakeDirectory = dir };

    private void Seed(string id, string state)
    {
        using var db = new BakeDb(BakePaths.Db(Config));
        db.Migrate();
        db.UpsertSuggestion(new BakeSuggestionRecord
        {
            Id = id, ClusterKey = id, Source = "preset", Title = id, Description = "test",
            State = state, PayloadJson = "{\"tool\":\"find_items_by_name\"}"
        });
    }

    [Fact]
    public void Active_list_excludes_accepted_dismissed_and_archived_suggestions()
    {
        Seed("open", BakeSuggestionStates.Open);
        Seed("accepted", BakeSuggestionStates.Accepted);
        Seed("dismissed", BakeSuggestionStates.Dismissed);
        Seed("archived", BakeSuggestionStates.Archived);
        var data = JObject.Parse(new ToolBakerTools(Config).ListBakeSuggestions());
        Assert.Equal(new[] { "open" }, data["suggestions"]!.Select(x => x.Value<string>("id")).ToArray());
    }

    [Fact]
    public async Task Dismiss_hides_suggestion_until_thirty_days_and_reports_deadline()
    {
        Seed("snooze", BakeSuggestionStates.Open);
        var before = DateTimeOffset.UtcNow.AddDays(30);
        var tools = new ToolBakerWriteTools(new PluginClient(Config), Config);
        var result = JObject.Parse(await tools.DismissBakeSuggestion("snooze", default));
        Assert.True(result.Value<bool>("ok"));
        Assert.InRange(result["snooze_until"]!.ToObject<DateTimeOffset>(), before,
            DateTimeOffset.UtcNow.AddDays(30));
        Assert.Empty(JObject.Parse(new ToolBakerTools(Config).ListBakeSuggestions())["suggestions"]!);
    }

    // T-19: accepting an accepted (or archived) suggestion compiled a second baked tool from it.
    [Theory]
    [InlineData(BakeSuggestionStates.Accepted)]
    [InlineData(BakeSuggestionStates.Archived)]
    public async Task Accepting_a_suggestion_that_is_not_active_or_dismissed_fails_with_invalid_state(string state)
    {
        Seed("done", state);
        var applied = false;
        using var db = new BakeDb(BakePaths.Db(Config));
        db.Migrate();

        var result = JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(db, "done", "second_tool",
            pluginApply: _ => { applied = true; return Task.FromResult(new JObject { ["success"] = true }); }));

        Assert.False(result.Value<bool>("ok"));
        Assert.Equal("invalid_state", result.Value<string>("error_code"));
        Assert.False(applied);
        Assert.Equal(state, db.GetSuggestion("done")!.State);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 10, 9, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Snooze_is_idempotent_and_becomes_active_exactly_at_deadline()
    {
        Seed("expiry", BakeSuggestionStates.Open);
        var clock = new Clock();
        var writer = new ToolBakerWriteTools(new PluginClient(Config), Config, clock);
        var reader = new ToolBakerTools(Config, clock);
        var first = JObject.Parse(await writer.DismissBakeSuggestion("expiry", default));
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero),
            first["snooze_until"]!.ToObject<DateTimeOffset>());
        clock.Now = clock.Now.AddDays(29);
        var replay = JObject.Parse(await writer.DismissBakeSuggestion("expiry", default));
        Assert.Equal(first["snooze_until"], replay["snooze_until"]);
        Assert.Empty(JObject.Parse(reader.ListBakeSuggestions())["suggestions"]!);
        clock.Now = clock.Now.AddDays(1);
        var active = JObject.Parse(reader.ListBakeSuggestions())["suggestions"]!;
        Assert.Single(active);
        Assert.Equal("open", active[0]!.Value<string>("state"));
    }

    [Fact]
    public async Task Adaptive_bake_can_be_disabled_via_cli_or_json_and_gates_registration_and_tools()
    {
        using var scope = new EnvScope()
            .Set("BIMWRIGHT_NWD_READ_ONLY", null)
            .Set("BIMWRIGHT_NWD_ENABLE_SEND_CODE", null)
            .Set("BIMWRIGHT_NWD_ENABLE_TOOLBAKER", null)
            .Set("BIMWRIGHT_NWD_ENABLE_ADAPTIVE_BAKE", null)
            .Set("BIMWRIGHT_NWD_TOOLSETS", null);
        Assert.True(NwdMcpConfig.Load(Array.Empty<string>()).EnableAdaptiveBake);
        Assert.False(NwdMcpConfig.Load(new[] { "--disable-adaptive-bake" }).EnableAdaptiveBake);
        Assert.True(NwdMcpConfig.Load(new[] { "--disable-adaptive-bake", "--enable-adaptive-bake" }).EnableAdaptiveBake);

        Directory.CreateDirectory(dir);
        var cfgPath = Path.Combine(dir, "cfg.json");
        File.WriteAllText(cfgPath, """{ "enableAdaptiveBake": false }""");
        var fromJson = NwdMcpConfig.Load(new[] { "--config", cfgPath });
        Assert.False(fromJson.EnableAdaptiveBake);
        Assert.True(NwdMcpConfig.Load(new[] { "--config", cfgPath, "--enable-adaptive-bake" }).EnableAdaptiveBake);

        var registered = Program.ResolveToolMethodsForRegistration(fromJson)
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(40, registered.Count);
        Assert.Contains("nwd_list_baked_tools", registered);
        Assert.Contains("nwd_run_baked_tool", registered);
        Assert.DoesNotContain("nwd_list_bake_suggestions", registered);
        Assert.DoesNotContain("nwd_create_bake_issue_draft", registered);
        Assert.DoesNotContain("nwd_accept_bake_suggestion", registered);
        Assert.DoesNotContain("nwd_dismiss_bake_suggestion", registered);

        var disabledAdaptive = new NwdMcpConfig { BakeDirectory = dir, EnableAdaptiveBake = false };
        var reader = new ToolBakerTools(disabledAdaptive);
        var writer = new ToolBakerWriteTools(new PluginClient(disabledAdaptive), disabledAdaptive);
        Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)JObject.Parse(reader.ListBakeSuggestions())["error"]?["code"]);
        Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)JObject.Parse(reader.CreateBakeIssueDraft("s1"))["error"]?["code"]);
        Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)JObject.Parse(await writer.AcceptBakeSuggestion("s1", "valid_tool", default))["error"]?["code"]);
        Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)JObject.Parse(await writer.DismissBakeSuggestion("s1", default))["error"]?["code"]);
        Assert.NotNull(JObject.Parse(reader.ListBakedTools())["tools"]);

        var disabledBaker = new NwdMcpConfig { BakeDirectory = dir, EnableToolBaker = false };
        var noBakerReader = new ToolBakerTools(disabledBaker);
        var noBakerWriter = new ToolBakerWriteTools(new PluginClient(disabledBaker), disabledBaker);
        Assert.Equal("TOOLBAKER_DISABLED", (string?)JObject.Parse(noBakerReader.ListBakedTools())["error"]?["code"]);
        Assert.Equal("TOOLBAKER_DISABLED", (string?)JObject.Parse(await noBakerWriter.RunBakedTool("t", "{}", "inline", default))["error"]?["code"]);
    }

    [Fact]
    public async Task Accept_rejects_invalid_names_and_preserves_iso_date_strings_in_payload()
    {
        Seed("date_case", BakeSuggestionStates.Open);
        using var db = new BakeDb(BakePaths.Db(Config));
        db.Migrate();
        db.UpsertSuggestion(new BakeSuggestionRecord
        {
            Id = "date_case",
            ClusterKey = "date_case",
            Source = "preset",
            Title = "date_case",
            Description = "test",
            State = BakeSuggestionStates.Open,
            PayloadJson = "{\"tool\":\"find_items_by_name\",\"fixed_args\":{\"since\":\"2026-12-06T00:00:00Z\"}}"
        });

        Assert.Equal("invalid_name", (string?)JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(db, "date_case", "valid_name\n"))["error_code"]);
        Assert.Equal("invalid_name", (string?)JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(db, "date_case", "con"))["error_code"]);
        Assert.Equal("invalid_name", (string?)JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(db, "date_case", "nul"))["error_code"]);

        JObject? captured = null;
        var accepted = JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(
            db,
            "date_case",
            "date_filter_tool",
            pluginApply: req =>
            {
                captured = req;
                return Task.FromResult(new JObject { ["success"] = true });
            }));
        Assert.True(accepted.Value<bool>("ok"));
        Assert.NotNull(captured);
        var sinceToken = captured!["fixed_args"]!["since"]!;
        Assert.Equal(JTokenType.String, sinceToken.Type);
        Assert.Equal("2026-12-06T00:00:00Z", sinceToken.Value<string>());
    }

    [Fact]
    public async Task RunBakedTool_bad_paramsJson_error_names_paramsJson()
    {
        var writer = new ToolBakerWriteTools(new PluginClient(Config), Config);
        var result = JObject.Parse(await writer.RunBakedTool("any_tool", "not-json", "inline", default));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("paramsJson", (string?)result["error"]?["message"]);
    }

    [Fact]
    public void CreateBakeIssueDraft_redacts_secrets_urls_paths_and_model_files_while_keeping_metadata()
    {
        using (var db = new BakeDb(BakePaths.Db(Config)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = "sug-redact-01",
                ClusterKey = "cluster-redact",
                Source = "preset",
                Score = 12,
                State = BakeSuggestionStates.Open,
                Title = @"Audit C:\Users\alice\My Models\Hospital_A.nwd via https://bim.corp.internal/api?k=1 sk-title1234567890 api_key=""title-secret"" for Tower_B.nwf",
                Description = "Inspect \\\\fileserver\\BIM Share\\Site_Coord.nwf and D:/Projects/ClientX/Level1.nwc with Bearer eyJdescToken.abc.def\n"
                    + "Also http://intranet.local:8080/hook password=descPass123 token=descTok456 secret='descSec789' and \"Master Model.nwd\" and Standalone_Cache.nwc",
                PayloadJson = new JObject
                {
                    ["tool"] = "find_items_by_name",
                    ["fixed_args"] = new JObject
                    {
                        ["model"] = "Hospital Tower.nwd",
                        ["coord"] = "Site_Master.nwf",
                        ["cache"] = "MEP_L01.nwc",
                        ["file_path"] = @"C:\Users\bob\ClientY\Tower.nwd",
                        ["unc_path"] = @"\\nas01\BIM Projects\Coord\Master.nwf",
                        ["endpoint"] = "https://vault.corp.internal/v2/models/Hospital.nwd?token=urlTok999",
                        ["api_key"] = "sk-jsonKey1234567890",
                        ["password"] = "jsonPassSecret!",
                        ["token"] = "jsonTokSecret!",
                        ["secret"] = "jsonSecSecret!",
                        ["auth"] = "Bearer eyJpayloadToken.xyz.123",
                        ["snippet"] = "var api_key = \"codeSecretKey\"; var pwd = 'codePassVal';"
                    }
                }.ToString(Newtonsoft.Json.Formatting.None)
            });
        }

        var response = JObject.Parse(new ToolBakerTools(Config).CreateBakeIssueDraft("sug-redact-01"));

        Assert.True(response.Value<bool>("ok"));
        var title = response["issue"]!.Value<string>("title")!;
        var body = response["issue"]!.Value<string>("body")!;
        var combined = title + "\n" + body;

        var forbidden = new[]
        {
            "alice", "bob", "My Models", "ClientX", "ClientY", "fileserver", "BIM Share", "nas01", "BIM Projects",
            "bim.corp.internal", "intranet.local", "vault.corp.internal", "http://", "https://",
            "Hospital_A.nwd", "Tower_B.nwf", "Site_Coord.nwf", "Level1.nwc", "Master Model.nwd", "Standalone_Cache.nwc",
            "Hospital Tower.nwd", "Site_Master.nwf", "MEP_L01.nwc", "Tower.nwd", "Master.nwf", "Hospital.nwd",
            "sk-title1234567890", "title-secret", "eyJdescToken", "descPass123", "descTok456", "descSec789",
            "urlTok999", "sk-jsonKey1234567890", "jsonPassSecret!", "jsonTokSecret!", "jsonSecSecret!",
            "eyJpayloadToken", "codeSecretKey", "codePassVal"
        };
        foreach (var sensitive in forbidden)
            Assert.DoesNotContain(sensitive, combined, StringComparison.OrdinalIgnoreCase);

        Assert.StartsWith("[ToolBaker] ", title, StringComparison.Ordinal);
        Assert.Contains("- id: `sug-redact-01`", body, StringComparison.Ordinal);
        Assert.Contains("- source: `preset`", body, StringComparison.Ordinal);
        Assert.Contains("- score: `12`", body, StringComparison.Ordinal);

        const string fenceStart = "```json\n";
        var payloadStart = body.IndexOf(fenceStart, StringComparison.Ordinal);
        Assert.True(payloadStart >= 0);
        var payloadEnd = body.IndexOf("\n```", payloadStart + fenceStart.Length, StringComparison.Ordinal);
        Assert.True(payloadEnd > payloadStart);
        var redactedPayload = JObject.Parse(body.Substring(payloadStart + fenceStart.Length, payloadEnd - (payloadStart + fenceStart.Length)));
        Assert.Equal("find_items_by_name", redactedPayload.Value<string>("tool"));
        Assert.Equal("***", redactedPayload["fixed_args"]!.Value<string>("api_key"));
        Assert.Equal("***", redactedPayload["fixed_args"]!.Value<string>("password"));
        Assert.Equal("***", redactedPayload["fixed_args"]!.Value<string>("token"));
        Assert.Equal("***", redactedPayload["fixed_args"]!.Value<string>("secret"));
        Assert.Equal("<url>", redactedPayload["fixed_args"]!.Value<string>("endpoint"));
        Assert.Equal("<path>", redactedPayload["fixed_args"]!.Value<string>("file_path"));
        Assert.Equal("<path>", redactedPayload["fixed_args"]!.Value<string>("unc_path"));
        Assert.Equal("<model_file>", redactedPayload["fixed_args"]!.Value<string>("model"));
        Assert.Equal("<model_file>", redactedPayload["fixed_args"]!.Value<string>("coord"));
        Assert.Equal("<model_file>", redactedPayload["fixed_args"]!.Value<string>("cache"));
    }

    [Fact]
    public void CreateBakeIssueDraft_preserves_prose_and_uppercase_sketch_ids_while_redacting_real_credentials()
    {
        using (var db = new BakeDb(BakePaths.Db(Config)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = "sug-fp-01",
                ClusterKey = "cluster-fp",
                Source = "preset",
                Score = 5,
                State = BakeSuggestionStates.Open,
                Title = "Basic clash review for SK-001-REV2 with Bearer tokens",
                Description = "Basic clash review notes for SK-001-REV2.\n"
                    + "Header Authorization: Basic dXNlcjpwYXNz\n"
                    + "Token Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig and sk-live1234567890",
                PayloadJson = new JObject
                {
                    ["tool"] = "find_items_by_name",
                    ["fixed_args"] = new JObject
                    {
                        ["label"] = "Basic clash review",
                        ["sheet"] = "SK-001-REV2",
                        ["note"] = "Document Bearer tokens usage"
                    }
                }.ToString(Newtonsoft.Json.Formatting.None)
            });
        }

        var response = JObject.Parse(new ToolBakerTools(Config).CreateBakeIssueDraft("sug-fp-01"));

        Assert.True(response.Value<bool>("ok"));
        var title = response["issue"]!.Value<string>("title")!;
        var body = response["issue"]!.Value<string>("body")!;
        var combined = title + "\n" + body;

        Assert.Contains("Basic clash review", title, StringComparison.Ordinal);
        Assert.Contains("SK-001-REV2", title, StringComparison.Ordinal);
        Assert.Contains("Bearer tokens", title, StringComparison.Ordinal);
        Assert.Contains("Basic clash review notes for SK-001-REV2.", body, StringComparison.Ordinal);
        Assert.Contains("Document Bearer tokens usage", body, StringComparison.Ordinal);

        Assert.DoesNotContain("dXNlcjpwYXNz", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOi", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live1234567890", combined, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("vi-VN")]
    [InlineData("ru-RU")]
    [InlineData("es-ES")]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    public void CreateBakeIssueDraft_writes_the_score_with_a_dot_in_any_culture(string culture)
    {
        using (var db = new BakeDb(BakePaths.Db(Config)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = "sug-score-01", ClusterKey = "cluster-score", Source = "preset", Title = "Score", Description = "test", Score = 4.5,
                State = BakeSuggestionStates.Open, PayloadJson = "{\"tool\":\"find_items_by_name\"}"
            });
        }

        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var response = JObject.Parse(new ToolBakerTools(Config).CreateBakeIssueDraft("sug-score-01"));
            var line = response["issue"]!.Value<string>("body")!.Split('\n').Single(x => x.StartsWith("- score:", StringComparison.Ordinal));
            Assert.Equal("- score: `4.5`", line);
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }
}
