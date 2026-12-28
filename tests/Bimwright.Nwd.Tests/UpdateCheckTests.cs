using System;
using System.IO;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Update;
using Xunit;

namespace Bimwright.Nwd.Tests;

public sealed class UpdateCheckTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-update-test-" + Guid.NewGuid().ToString("N"));
    private string StatePath => Path.Combine(_dir, "update-check.json");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void ParseLatestRelease_returns_only_the_tag_and_the_release_page()
    {
        var json = """
        {
          "tag_name": "v2.6.0",
          "html_url": "https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0",
          "draft": false,
          "prerelease": false,
          "body": "### Highlights\n- **Faster** search using `nwd_find_items` ([PR #42](https://github.com/bimwright/nwd-mcp/pull/42))\n\n### Distribution\n- NuGet\n"
        }
        """;

        var parsed = UpdateChecker.ParseLatestRelease(json);
        Assert.Equal(Tuple.Create("v2.6.0", "https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0"), parsed);
    }

    [Fact]
    public void ParseLatestRelease_ignores_prerelease_and_draft()
    {
        Assert.Null(UpdateChecker.ParseLatestRelease("""{"tag_name":"v2.6.0","prerelease":true,"draft":false}"""));
        Assert.Null(UpdateChecker.ParseLatestRelease("""{"tag_name":"v2.6.0","prerelease":false,"draft":true}"""));
        Assert.Null(UpdateChecker.ParseLatestRelease("""{"tag_name":"v2.6.0-rc.1","prerelease":false,"draft":false}"""));
    }

    [Fact]
    public async Task CheckAsync_respects_startup_and_interactive_intervals_and_caches_the_release()
    {
        var calls = 0;
        var t0 = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
        Task<string?> Fetch(System.Threading.CancellationToken _)
        {
            calls++;
            return Task.FromResult<string?>("""{"tag_name":"v2.6.0","html_url":"https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0","draft":false,"prerelease":false,"body":"- New clash filter"}""");
        }

        var first = await UpdateChecker.CheckAsync("2.5.2", StatePath, Fetch, t0);
        Assert.NotNull(first);
        Assert.Equal(1, calls);
        Assert.Equal("v2.5.2", first!.CurrentVersion);
        Assert.Equal("v2.6.0", first.LatestVersion);
        Assert.DoesNotContain("New clash filter", File.ReadAllText(StatePath)); // release notes are not kept

        // 3 hours later: within both 24h and 4h cooldowns -> no extra fetch, cached release preserved
        Assert.Equal(TimeSpan.FromHours(4), UpdateChecker.InteractiveCheckInterval);
        var second = await UpdateChecker.CheckAsync("2.5.2", StatePath, Fetch, t0.AddHours(3), UpdateChecker.InteractiveCheckInterval);
        Assert.Equal(1, calls);
        Assert.Equal("v2.6.0", second?.LatestVersion);
        Assert.Equal("https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0", second?.ReleaseUrl);

        // 4 hours + 5 minutes later with interactive 4h interval -> fetches again
        var third = await UpdateChecker.CheckAsync("2.5.2", StatePath, Fetch, t0.AddHours(4).AddMinutes(5), UpdateChecker.InteractiveCheckInterval);
        Assert.Equal(2, calls);
        Assert.Equal("v2.6.0", third?.LatestVersion);
    }

    [Fact]
    public void PluginSettings_LoadDisableUpdateCheck_honors_env_over_json_and_fails_closed_on_corrupt_json()
    {
        var prevPath = Bimwright.Nwd.Shared.Config.PluginSettings.FilePathOverride;
        var configPath = Path.Combine(_dir, "nwdmcp.config.json");
        Directory.CreateDirectory(_dir);
        try
        {
            Bimwright.Nwd.Shared.Config.PluginSettings.FilePathOverride = configPath;
            Assert.False(Bimwright.Nwd.Shared.Config.PluginSettings.LoadDisableUpdateCheck(_ => null));
            Assert.True(Bimwright.Nwd.Shared.Config.PluginSettings.LoadDisableUpdateCheck(
                name => name == UpdateChecker.DisableEnvVar ? "yes" : null));

            File.WriteAllText(configPath, "{\"disableUpdateCheck\": true}");
            Assert.True(Bimwright.Nwd.Shared.Config.PluginSettings.LoadDisableUpdateCheck(_ => null));
            Assert.False(Bimwright.Nwd.Shared.Config.PluginSettings.LoadDisableUpdateCheck(
                name => name == UpdateChecker.DisableEnvVar ? "0" : null));

            File.WriteAllText(configPath, "{not-valid-json");
            Assert.True(Bimwright.Nwd.Shared.Config.PluginSettings.LoadDisableUpdateCheck(_ => null));
        }
        finally
        {
            Bimwright.Nwd.Shared.Config.PluginSettings.FilePathOverride = prevPath;
        }
    }

    [Fact]
    public async Task State_file_of_an_older_version_with_release_notes_still_reads()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(StatePath, """
        {
          "lastCheckedUtc": "2026-11-26T10:00:00Z",
          "latestTag": "v2.6.0",
          "latestUrl": "https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0",
          "latestNotes": "Highlights\n• New clash filter",
          "skippedVersion": "v2.6.0"
        }
        """);

        var info = await UpdateChecker.CheckAsync("2.5.2", StatePath,
            _ => throw new InvalidOperationException("The saved check is recent, so nothing may be requested."),
            new DateTime(2026, 11, 26, 11, 0, 0, DateTimeKind.Utc));

        Assert.NotNull(info);
        Assert.Equal("v2.6.0", info!.LatestVersion);
        Assert.Equal("https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0", info.ReleaseUrl);
        Assert.True(info.IsSkipped);

        UpdateChecker.SkipVersion("v2.6.1", StatePath);
        var saved = UpdateCheckState.Load(StatePath);
        Assert.Equal("v2.6.0", saved.LatestTag);
        Assert.Equal("v2.6.1", saved.SkippedVersion);
        Assert.DoesNotContain("latestNotes", File.ReadAllText(StatePath));
    }

    [Fact]
    public void SkipVersion_marks_matching_latest_as_skipped()
    {
        var state = new UpdateCheckState { LatestTag = "v2.6.0", LatestUrl = UpdateChecker.ReleasesLatestUrl };
        state.Save(StatePath);

        UpdateChecker.SkipVersion("v2.6.0", StatePath);
        var info = UpdateChecker.FromState("2.5.2", UpdateCheckState.Load(StatePath));

        Assert.NotNull(info);
        Assert.True(info!.IsSkipped);
    }

    [Theory]
    [InlineData("v2.6.0")]
    [InlineData("2.6.0")]
    public void BuildAgentPrompt_is_four_lines_and_never_doubles_v_prefix(string latest)
    {
        var prompt = UpdateNoticeText.BuildAgentPrompt(new UpdateInfo
        {
            CurrentVersion = "v2.5.2",
            LatestVersion = latest,
            ReleaseUrl = "https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0",
        });

        Assert.Equal(new[]
        {
            "Please help me update nwd-mcp (the Navisworks MCP server and plug-in by bimwright).",
            "Installed version: v2.5.2",
            "Latest version: v2.6.0",
            "Release page: https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.0",
        }, prompt.Replace("\r\n", "\n").Split('\n'));
    }
}
