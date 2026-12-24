using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bimwright.Nwd.Server;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// BW-PERM-001: Claude Desktop reads readOnlyHint/destructiveHint to decide when to ask.
/// Every tool except the send_code escape hatch declares all four hints explicitly.
/// </summary>
public sealed class ToolAnnotationTests
{
    private const string SendCode = "nwd_send_code";

    // BW-PERM-001 Q5: a tool that deletes or overwrites existing data is destructive even when it can be undone.
    // nwd_accept_bake_suggestion overwrites the suggestion's state (open or dismissed -> accepted) for good.
    // nwd_import_model changes the open document; merge folds the file into the models already open (owner decision #9).
    // Q9 (BW-PERM-001, rvt-mcp values for the same tools): saving or deleting a code module or a user skill replaces or
    // removes local storage that no undo restores.
    // Clash: a run re-marks earlier results (gone clashes turn resolved) and an update overwrites status, assignee and
    // description, so both change existing data.
    private static readonly string[] Destructive =
    {
        "nwd_open_file", "nwd_hide_items", "nwd_unhide_all", "nwd_run_baked_tool", "nwd_dismiss_bake_suggestion",
        "nwd_accept_bake_suggestion", "nwd_import_model",
        "nwd_save_code_module", "nwd_delete_code_module", "nwd_save_skill", "nwd_delete_skill",
        "nwd_run_clash_test", "nwd_update_clash_results"
    };

    internal static IReadOnlyList<Tool> ToolsFor(NwdMcpConfig config)
        => Program.ResolveToolMethodsForRegistration(config)
            .Select(m => McpServerTool.Create(m, _ => throw new InvalidOperationException("not invoked")).ProtocolTool)
            .ToList();

    private static IReadOnlyList<Tool> Full()
        => ToolsFor(new NwdMcpConfig { Toolsets = new() { "all" }, EnableSendCode = true });

    [Fact]
    public void EveryToolExceptSendCodeDeclaresAllHints()
    {
        foreach (var tool in Full().Where(t => t.Name != SendCode))
        {
            var a = tool.Annotations;
            Assert.True(a != null, $"{tool.Name} has no annotations");
            Assert.True(a!.ReadOnlyHint.HasValue, $"{tool.Name} ReadOnly");
            Assert.True(a.DestructiveHint.HasValue, $"{tool.Name} Destructive");
            Assert.True(a.IdempotentHint.HasValue, $"{tool.Name} Idempotent");
            Assert.Equal(tool.Name == "nwd_health_check", a.OpenWorldHint);
        }
    }

    [Fact]
    public void SendCodeIsOutOfScopeAndLeftUnannotated()
    {
        var sendCode = Full().Single(t => t.Name == SendCode);
        Assert.True(sendCode.Annotations?.ReadOnlyHint == null && sendCode.Annotations?.DestructiveHint == null);
    }

    [Fact]
    public void ListGetFindToolsAreReadOnly()
    {
        foreach (var tool in Full().Where(t => t.Name.StartsWith("nwd_list_") || t.Name.StartsWith("nwd_get_") || t.Name.StartsWith("nwd_find_")))
        {
            Assert.True(tool.Annotations!.ReadOnlyHint, $"{tool.Name} should be read-only");
            Assert.False(tool.Annotations.DestructiveHint, $"{tool.Name} should not be destructive");
        }
    }

    [Fact]
    public void DestructiveToolsAreMarked()
    {
        var tools = Full().ToDictionary(t => t.Name);
        foreach (var name in Destructive)
        {
            Assert.False(tools[name].Annotations!.ReadOnlyHint, $"{name} ReadOnly");
            Assert.True(tools[name].Annotations!.DestructiveHint, $"{name} Destructive");
        }
        var others = tools.Values.Where(t => t.Name != SendCode && !Destructive.Contains(t.Name));
        foreach (var tool in others)
            Assert.False(tool.Annotations!.DestructiveHint, $"{tool.Name} is not in the destructive list");
    }

    [Fact]
    public void ReadOnlySurfaceContainsOnlyReadOnlyTools()
    {
        var tools = ToolsFor(new NwdMcpConfig { Toolsets = new() { "all" }, ReadOnly = true, EnableSendCode = true });
        Assert.DoesNotContain(tools, t => t.Name == "nwd_switch_target");
        foreach (var tool in tools)
            Assert.True(tool.Annotations!.ReadOnlyHint, $"{tool.Name} is exposed under --read-only");
    }

    // FC-SRV-06, BW-PERM-001 R-C: Safety & permissions block is present at the end with all required rules.
    [Fact]
    public void InstructionsEndWithSafetyBlock()
    {
        Assert.StartsWith("Safety & permissions:", ServerInstructions.SafetyAndPermissions);
        Assert.EndsWith(ServerInstructions.SafetyAndPermissions, ServerInstructions.Text);
        foreach (var rule in new[]
                 {
                     "prefer read tools", "not create in this session", "confirmation",
                     "baked tool", "nwd_send_code", "report the denial", "project folder", "full paths"
                 })
            Assert.Contains(rule, ServerInstructions.SafetyAndPermissions);
    }

    private static System.IO.DirectoryInfo FindRepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "README.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!;
    }

    [Fact]
    public void SafetyDocAllowListMatchesReadOnlyTools()
    {
        var root = FindRepoRoot();
        var safetyPath = System.IO.Path.Combine(root.FullName, "docs", "safety.md");
        Assert.True(System.IO.File.Exists(safetyPath), "docs/safety.md must exist with the generated read-only allowlist");
        var text = System.IO.File.ReadAllText(safetyPath);
        var block = System.Text.RegularExpressions.Regex.Match(
            text,
            @"<!-- read-only-allowlist:start -->(.*?)<!-- read-only-allowlist:end -->",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(block.Success, "docs/safety.md must contain a read-only allowlist block");
        var listed = System.Text.RegularExpressions.Regex.Matches(block.Groups[1].Value, @"mcp__nwd-mcp__(nwd_\w+)")
            .Select(m => m.Groups[1].Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(listed.Length, listed.Distinct(StringComparer.Ordinal).Count());
        var readOnly = Full().Where(t => t.Annotations?.ReadOnlyHint == true)
            .Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(readOnly, listed);
        Assert.DoesNotContain(SendCode, listed);
        Assert.Contains("mcp__nwd-mcp__*", text);
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("README.vi.md")]
    [InlineData("README.zh-CN.md")]
    [InlineData("README.ja.md")]
    public void EveryReadmeWarnsAgainstWildcardsAndLinksSafetyDoc(string readme)
    {
        var root = FindRepoRoot();
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(root.FullName, readme));
        Assert.Contains("mcp__nwd-mcp__*", text);
        Assert.Contains("docs/safety.md", text);
    }

    [Fact]
    public void OpenFileDoesNotDiscardByDefault()
    {
        var method = typeof(Bimwright.Nwd.Server.Tools.FileWriteTools).GetMethod("OpenFile")!;
        var discard = method.GetParameters().Single(p => p.Name == "discardChanges");
        Assert.Equal(false, discard.DefaultValue);
    }
}
