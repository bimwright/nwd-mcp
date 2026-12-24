using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Nwd.Server;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

#pragma warning disable MCPEXP005
/// <summary>
/// Bundled MCP Skills (BW-MCP-UPGRADE-001 §7.4: SKILL-ROLES, SKILL-BUNDLED, SKILL-FALLBACK, SKILL-PROMPT-LOG),
/// tested through the real server: each test starts the built gateway over stdio with a temporary LOCALAPPDATA.
/// </summary>
// Starts the server with this process's environment: kept out of parallel runs with tests that set BIMWRIGHT_NWD_*.
[Collection("Process environment")]
public sealed class McpSkillsProtocolTests : IDisposable
{
    private const string ClientName = "nwd-skills-client";
    private static readonly Regex ToolName = new(@"\bnwd_[a-z_]+\b", RegexOptions.CultureInvariant);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nwd-skills-" + Guid.NewGuid().ToString("N"));

    public McpSkillsProtocolTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    // SKILL-BUNDLED: initialize (2025-11-25) and server/discover (2026-07-28) both advertise the Skills extension;
    // a tool set that offers no skill (meta alone) does not advertise it.
    [Theory]
    [InlineData(null, "2026-07-28", "all", true)]
    [InlineData("2025-11-25", "2025-11-25", "all", true)]
    [InlineData(null, "2026-07-28", "meta", false)]
    public async Task SKILL_BUNDLED_initialize_and_discover_advertise_skills_when_skills_are_served(
        string? requestedProtocol, string expectedProtocol, string toolsets, bool expected)
    {
        await WithClientAsync(new[] { "--toolsets", toolsets }, requestedProtocol, async (client, ct) =>
        {
            Assert.Equal(expectedProtocol, client.NegotiatedProtocolVersion);
            Assert.Equal(expected, client.ServerCapabilities.SupportsSkills());
            if (expected && expectedProtocol == "2026-07-28")
                Assert.Equal(4, (await client.ListSkillsAsync(cancellationToken: ct)).Count);
        });
    }

    // SKILL-BUNDLED, SKILL-ROLES, SKILL-FALLBACK: skills/list, skills/get and resources/read return the generated
    // SKILL.md of each bundled skill for the mode; every tool a skill names is registered in that same server
    // (full, --read-only, reduced --toolsets); the files stay within the Claude Code limits (100 skills, 100 KB a
    // file, 400 KB a skill) and repeat no sentence of the server instructions, which keep the safety rules.
    [Theory]
    [InlineData("all", false, new[] { "nwd-getting-started", "nwd-find-and-inspect", "nwd-review", "nwd-change" })]
    [InlineData("all", true, new[] { "nwd-getting-started", "nwd-find-and-inspect", "nwd-review" })]
    [InlineData("query,sets", false, new[] { "nwd-getting-started", "nwd-find-and-inspect" })]
    public async Task SKILL_BUNDLED_skills_are_listed_got_and_read_and_name_only_tools_registered_in_the_mode(
        string toolsets, bool readOnly, string[] expectedSkills)
    {
        await WithClientAsync(new[] { "--toolsets", toolsets, "--read-only", readOnly ? "true" : "false" }, null, async (client, ct) =>
        {
            Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);
            var tools = (await client.ListToolsAsync(cancellationToken: ct)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            var registered = new NwdSkills.RegisteredTools(tools);

            var skills = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.True(skills.Count <= 100);
            Assert.Equal(expectedSkills.Select(n => "skill://" + n + "/SKILL.md").ToArray(), skills.Select(s => s.Uri).ToArray());

            var markdownByName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var listed in skills)
            {
                var detail = await client.GetSkillAsync(listed.Uri, cancellationToken: ct);
                Assert.Equal(listed.Uri, detail.Uri);
                var def = NwdSkills.All.Single(d => d.Uri == listed.Uri);
                Assert.Equal(def.Name, detail.Name);
                Assert.Equal(def.Description, detail.Description);

                // ReadSkillResourceAsync checks the content against the manifest digest and size.
                var read = await client.ReadSkillResourceAsync(detail, detail.Uri, cancellationToken: ct);
                var markdown = ((TextResourceContents)Assert.Single(read.Contents)).Text;
                Assert.Equal(NwdSkills.BuildMarkdown(def, registered), markdown);
                Assert.StartsWith("---\nname: " + def.Name + "\n", markdown, StringComparison.Ordinal);
                Assert.True(Encoding.UTF8.GetByteCount(markdown) <= 100 * 1024, listed.Uri + " exceeds 100 KB");

                var named = ToolName.Matches(markdown).Select(m => m.Value).Distinct().ToArray();
                Assert.NotEmpty(named);
                foreach (var tool in named)
                    Assert.True(tools.Contains(tool), $"{def.Name} names {tool}, which this server does not register.");
                AssertNoInstructionsRepeated(def.Name, markdown);
                markdownByName[def.Name] = markdown;
            }

            // The mode decides the content, not only the list: a write tool appears exactly where it registers.
            foreach (var (skill, tool) in new[] { ("nwd-getting-started", "nwd_switch_target"), ("nwd-review", "nwd_hide_items") })
                if (markdownByName.TryGetValue(skill, out var text))
                    Assert.Equal(tools.Contains(tool), text.Contains(tool, StringComparison.Ordinal));
            if (readOnly)
                Assert.DoesNotContain(markdownByName.Values, text => text.Contains("nwd_switch_target", StringComparison.Ordinal)
                    || text.Contains("nwd_hide_items", StringComparison.Ordinal));
        });
    }

    // SKILL-BUNDLED: no skill names a tool that is not registered, for every single toolset and all of them,
    // writable and --read-only, with and without send_code (the resolver Program.cs registers tools with).
    [Theory]
    [InlineData("nwd-review", "nwd_list_clash_tests,nwd_get_clash_results")]
    [InlineData("nwd-change", "nwd_create_clash_test,nwd_run_clash_test,nwd_update_clash_results")]
    public void SKILL_BUNDLED_a_clash_only_session_gets_the_skill_with_the_clash_steps(string skill, string clashTools)
    {
        var tools = new NwdSkills.RegisteredTools(clashTools.Split(',').Append("nwd_switch_target"));

        var body = NwdSkills.RenderBody(Assert.Single(NwdSkills.Offered(tools), d => d.Name == skill), tools);

        Assert.All(clashTools.Split(','), tool => Assert.Contains(tool, body));
    }

    [Fact]
    public void SKILL_BUNDLED_every_offered_skill_names_only_registered_tools_in_every_toolset_mode()
    {
        foreach (var toolset in ToolsetFilter.KnownToolsets.Append("all"))
        foreach (var readOnly in new[] { false, true })
        foreach (var sendCode in new[] { true, false })
        {
            var config = new NwdMcpConfig { Toolsets = new() { toolset }, ReadOnly = readOnly, EnableSendCode = sendCode };
            var tools = Program.ResolveToolMethodsForRegistration(config)
                .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!)
                .ToHashSet(StringComparer.Ordinal);
            var registered = NwdSkills.RegisteredTools.For(config);
            foreach (var def in NwdSkills.Offered(registered))
            {
                var markdown = NwdSkills.BuildMarkdown(def, registered);
                var named = ToolName.Matches(markdown).Select(m => m.Value).Distinct().ToArray();
                Assert.True(named.Length > 0, $"{def.Name} is offered for {toolset} (read-only {readOnly}) but names no tool.");
                foreach (var tool in named)
                    Assert.True(tools.Contains(tool),
                        $"{def.Name} names {tool}, not registered for toolset {toolset} (read-only {readOnly}, send_code {sendCode}).");
            }
        }

        foreach (var def in NwdSkills.All)
        {
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", def.Name);
            Assert.True(def.Name.Length <= 64 && def.Description.Length <= 1024, def.Name);
        }
    }

    // SKILL-PROMPT-LOG: skills/list, skills/get (also an unknown URI, logged as "(unknown)") and the skill read are
    // written to the gateway call log in the temporary profile, never the client's text. With the call log off
    // (the default) nothing is written.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SKILL_PROMPT_LOG_skill_requests_are_logged_in_the_call_log_only_when_it_is_on(bool enableCallLog)
    {
        const string sentinel = "DO_NOT_LOG_SKILL_SENTINEL";
        var args = enableCallLog ? new[] { "--toolsets", "all", "--enable-call-log" } : new[] { "--toolsets", "all" };
        await WithClientAsync(args, null, async (client, ct) =>
        {
            Assert.Equal(4, (await client.ListSkillsAsync(cancellationToken: ct)).Count);
            var review = await client.GetSkillAsync("skill://nwd-review/SKILL.md", cancellationToken: ct);
            await client.ReadSkillResourceAsync(review, review.Uri, cancellationToken: ct);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.GetSkillAsync("skill://" + sentinel.ToLowerInvariant() + "/SKILL.md", cancellationToken: ct).AsTask());
        });

        var dataDir = Path.Combine(_root, "Bimwright", "nwd-mcp");
        var logPath = Path.Combine(dataDir, ToolCallLog.FileName);
        if (!enableCallLog)
        {
            Assert.False(File.Exists(logPath));
            Assert.Empty(Directory.Exists(dataDir) ? Directory.GetFiles(dataDir, "*.jsonl") : Array.Empty<string>());
            return;
        }

        var raw = File.ReadAllText(logPath);
        Assert.DoesNotContain(sentinel, raw, StringComparison.OrdinalIgnoreCase);
        var rows = File.ReadAllLines(logPath).Where(l => l.Length > 0).Select(JObject.Parse).ToArray();
        Assert.All(rows, row =>
        {
            Assert.Equal("stdio", (string?)row["params"]?["session"]);
            Assert.Equal(ClientName, (string?)row["params"]?["client"]);
        });
        Assert.Collection(rows,
            row => AssertRow(row, "skills/list", true, "count", "4"),
            row => AssertRow(row, "skills/get", true, "uri", "skill://nwd-review/SKILL.md"),
            row => AssertRow(row, "skills/read", true, "uri", "skill://nwd-review/SKILL.md"),
            row => AssertRow(row, "skills/get", false, "uri", "(unknown)"));
    }

    // Q9 9.3: a skill saved with nwd_save_skill is served after the bundled ones in skills/list, skills/get,
    // resources/list and resources/read (digest-checked by the client), and leaves all of them after nwd_delete_skill.
    [Fact]
    public async Task Q9_saved_user_skill_is_listed_and_read_with_the_bundled_skills_and_gone_after_delete()
    {
        const string uri = "skill://clash-review-checklist/SKILL.md";
        await WithClientAsync(new[] { "--toolsets", "all" }, null, async (client, ct) =>
        {
            var save = await client.CallToolAsync("nwd_save_skill", new Dictionary<string, object?>
            {
                ["name"] = "clash-review-checklist",
                ["description"] = "Team clash review steps.",
                ["content"] = "# Clash review\n1. List the sets with nwd_list_sets."
            }, cancellationToken: ct);
            Assert.NotEqual(true, save.IsError);
            Assert.True((bool?)JObject.Parse(((TextContentBlock)save.Content[0]).Text)["ok"]);

            // The repo's error envelope, with isError set: an existing skill is not replaced without overwrite.
            var again = await client.CallToolAsync("nwd_save_skill", new Dictionary<string, object?>
            {
                ["name"] = "clash-review-checklist", ["description"] = "Other.", ["content"] = "# Other"
            }, cancellationToken: ct);
            Assert.True(again.IsError);
            Assert.Equal("CONFLICT", (string?)JObject.Parse(((TextContentBlock)again.Content[0]).Text)["error"]?["code"]);

            var skills = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(NwdSkills.All.Select(d => d.Uri).Append(uri).ToArray(), skills.Select(s => s.Uri).ToArray());
            var detail = await client.GetSkillAsync(uri, cancellationToken: ct);
            Assert.Equal("Team clash review steps.", detail.Description);
            var read = await client.ReadSkillResourceAsync(detail, detail.Uri, cancellationToken: ct);
            var markdown = ((TextResourceContents)Assert.Single(read.Contents)).Text;
            Assert.Contains(UserSkillStore.ServedNotice, markdown, StringComparison.Ordinal);
            Assert.Contains("1. List the sets with nwd_list_sets.", markdown, StringComparison.Ordinal);
            Assert.Contains(uri, (await client.ListResourcesAsync(cancellationToken: ct)).Select(r => r.Uri));

            var delete = await client.CallToolAsync("nwd_delete_skill",
                new Dictionary<string, object?> { ["name"] = "clash-review-checklist" }, cancellationToken: ct);
            Assert.True((bool?)JObject.Parse(((TextContentBlock)delete.Content[0]).Text)["deleted"]);

            Assert.Equal(NwdSkills.All.Select(d => d.Uri).ToArray(), (await client.ListSkillsAsync(cancellationToken: ct)).Select(s => s.Uri).ToArray());
            Assert.DoesNotContain(uri, (await client.ListResourcesAsync(cancellationToken: ct)).Select(r => r.Uri));
            await Assert.ThrowsAnyAsync<Exception>(() => client.GetSkillAsync(uri, cancellationToken: ct).AsTask());
        });
    }

    private static void AssertRow(JObject row, string method, bool ok, string field, string value)
    {
        Assert.Equal(method, (string?)row["tool"]);
        Assert.Equal(ok, (bool?)row["ok"]);
        Assert.Equal(value, (string?)row["params"]?[field]);
    }

    // SKILL-ROLES / SKILL-FALLBACK: the instructions keep the rules; a skill does not copy any of their sentences.
    private static void AssertNoInstructionsRepeated(string skill, string markdown)
    {
        Assert.DoesNotContain("Safety & permissions", markdown, StringComparison.Ordinal);
        foreach (var sentence in Regex.Split(ServerInstructions.Text, @"(?<=[.;])\s+|\n").Select(s => s.Trim()).Where(s => s.Length >= 25))
            Assert.False(markdown.Contains(sentence, StringComparison.Ordinal), $"{skill} repeats the instructions: \"{sentence}\"");
    }

    private async Task WithClientAsync(string[] serverArgs, string? protocolVersion, Func<McpClient, CancellationToken, Task> body)
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var env = new Dictionary<string, string?> { ["LOCALAPPDATA"] = _root };
        foreach (var key in Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(k => k.ToString()!)
            .Where(k => k.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)))
            env[key] = null;

        // Generous: other suites load this machine.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "nwd-skills",
                Command = "dotnet",
                Arguments = new[] { serverAssembly }.Concat(serverArgs).Concat(new[] { "--timeout-ms", "1000" }).ToArray(),
                WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
                EnvironmentVariables = env,
            }),
            new McpClientOptions
            {
                ProtocolVersion = protocolVersion,
                ClientInfo = new Implementation { Name = ClientName, Version = "1.0" },
            },
            cancellationToken: cts.Token);
        await body(client, cts.Token);
    }
}
#pragma warning restore MCPEXP005
