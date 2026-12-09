using System;
using System.IO;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Config;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

[Collection("Toast snooze settings")]
public sealed class ConfigFailClosedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-cfg-failclosed-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousOverride;
    private readonly EnvScope _env;

    public ConfigFailClosedTests()
    {
        Directory.CreateDirectory(_dir);
        _previousOverride = PluginSettings.FilePathOverride;
        PluginSettings.FilePathOverride = Path.Combine(_dir, "nwdmcp.config.json");
        _env = new EnvScope()
            .Set(PluginSettings.EnvEnableToast, null)
            .Set(PluginSettings.EnvRecordCalls, null);
    }

    [Theory]
    [InlineData("{ \"readOnly\": ")]
    [InlineData("[]")]
    [InlineData("key,value\nreadOnly,true\n")]
    public void NwdMcpConfig_load_fails_closed_on_corrupt_or_non_object_file(string content)
    {
        var badPath = Path.Combine(_dir, "bad.json");
        File.WriteAllText(badPath, content);
        Assert.ThrowsAny<JsonException>(() => NwdMcpConfig.Load(new[] { "--config", badPath }));
    }

    [Fact]
    public void PluginSettings_preserves_all_nine_ui_keys_across_updates()
    {
        Assert.True(PluginSettings.SaveEnableToast(false));
        Assert.True(PluginSettings.SaveToastIdleSeconds(30));
        Assert.True(PluginSettings.SaveShowBranding(true));
        Assert.True(PluginSettings.SaveRecordCalls(true));
        Assert.True(PluginSettings.SaveToastPosition(new ToastPositionOptions(
            right: true, bottom: true, dragEnabled: true, offsetX: 12.5, offsetY: -8.25)));
        Assert.True(PluginSettings.SaveToastSnoozedDate("2026-12-06"));

        // Updating a single key must preserve every other UI key.
        Assert.True(PluginSettings.SaveShowBranding(false));

        var saved = JObject.Parse(File.ReadAllText(PluginSettings.FilePathOverride!));
        Assert.False(saved.Value<bool>("enableToast"));
        Assert.Equal(30, saved.Value<int>("toastIdleSeconds"));
        Assert.False(saved.Value<bool>("showBranding"));
        Assert.True(saved.Value<bool>("recordCalls"));
        Assert.Equal("right", saved.Value<string>("toastHorizontalAlign"));
        Assert.Equal("bottom", saved.Value<string>("toastVerticalAlign"));
        Assert.True(saved.Value<bool>("toastDragEnabled"));
        Assert.Equal(12.5, saved["toastDragOffset"]!.Value<double>("x"));
        Assert.Equal(-8.25, saved["toastDragOffset"]!.Value<double>("y"));
        Assert.Equal("2026-12-06", saved.Value<string>("toastSnoozedDate"));

        Assert.False(PluginSettings.LoadToastEnabled());
        Assert.Equal(30, PluginSettings.LoadToastIdleSeconds());
        Assert.False(PluginSettings.LoadShowBranding());
        Assert.True(PluginSettings.LoadRecordCalls());
        var pos = PluginSettings.LoadToastPosition();
        Assert.True(pos.Right);
        Assert.True(pos.Bottom);
        Assert.True(pos.DragEnabled);
        Assert.Equal(12.5, pos.OffsetX);
        Assert.Equal(-8.25, pos.OffsetY);
        Assert.Equal("2026-12-06", PluginSettings.LoadToastSnoozedDate());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("key,value\nenableToast,false\n")]
    public void PluginSettings_refuses_to_overwrite_corrupt_files(string corrupt)
    {
        var path = PluginSettings.FilePathOverride!;
        File.WriteAllText(path, corrupt);

        Assert.False(PluginSettings.SaveEnableToast(true));
        Assert.False(PluginSettings.SaveToastIdleSeconds(20));
        Assert.False(PluginSettings.SaveShowBranding(true));
        Assert.False(PluginSettings.SaveRecordCalls(true));
        Assert.False(PluginSettings.SaveToastPosition(new ToastPositionOptions(true, true, true, 1, 2)));
        Assert.False(PluginSettings.SaveToastSnoozedDate("2026-12-06"));
        Assert.Equal(corrupt, File.ReadAllText(path));
    }

    public void Dispose()
    {
        PluginSettings.FilePathOverride = _previousOverride;
        _env.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
