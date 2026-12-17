using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Reports;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Q11-Toast: glass opacity and Light/Dark theme (the rvt-mcp keys toastOpacity and toastTheme), drag on by default,
/// and the Reports window state (reportsWindow), through the real settings file.
/// </summary>
[Collection("Toast snooze settings")]
public sealed class ToastAppearanceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("nwd-toast-appearance-").FullName;
    private readonly string? _previousPath = PluginSettings.FilePathOverride;

    public ToastAppearanceTests() => PluginSettings.FilePathOverride = Path.Combine(_dir, "nwdmcp.config.json");

    private static string ConfigPath => PluginSettings.FilePathOverride!;

    public void Dispose()
    {
        PluginSettings.FilePathOverride = _previousPath;
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData(null, 80)]
    [InlineData(0, 50)]
    [InlineData(30, 50)]
    [InlineData(49, 50)]
    [InlineData(50, 50)]
    [InlineData(51, 52)]
    [InlineData(70, 70)]
    [InlineData(71, 72)]   // rounds to the 2% step
    [InlineData(85, 86)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void Opacity_is_clamped_to_50_100_and_snapped_to_two_percent(int? percent, int expected)
        => Assert.Equal(expected, PreferenceValues.ToastOpacityPercent(percent));

    // Q11-Toast: "auto" is gone; legacy "auto", empty and unknown values read as Light without an error.
    [Theory]
    [InlineData(" Dark ", "dark")]
    [InlineData("LIGHT", "light")]
    [InlineData("auto", "light")]
    [InlineData("AUTO", "light")]
    [InlineData("system", "light")]
    [InlineData("", "light")]
    [InlineData(null, "light")]
    public void Theme_accepts_light_and_dark_and_reads_anything_else_as_light(string? value, string expected)
        => Assert.Equal(expected, PreferenceValues.ToastTheme(value!));

    [Theory]
    [InlineData("dark", true)]
    [InlineData(" DARK ", true)]
    [InlineData("light", false)]
    [InlineData("auto", false)]
    [InlineData("neon", false)]
    [InlineData(null, false)]
    public void Only_the_dark_preference_resolves_to_dark_glass(string? theme, bool expected)
        => Assert.Equal(expected, PreferenceValues.ResolveToastDark(theme!));

    [Fact]
    public void Opacity_and_theme_round_trip_with_the_rvt_keys_and_keep_other_preferences()
    {
        File.WriteAllText(ConfigPath, "{\"enableToast\":false,\"other\":42}");
        Assert.Equal(PreferenceValues.DefaultToastOpacityPercent, PluginSettings.LoadToastOpacity());
        Assert.Equal("light", PluginSettings.LoadToastTheme());
        Assert.True(PluginSettings.SaveToastOpacity(91));
        Assert.True(PluginSettings.SaveToastTheme("Dark"));
        Assert.Equal(92, PluginSettings.LoadToastOpacity());
        Assert.Equal("dark", PluginSettings.LoadToastTheme());
        var json = JObject.Parse(File.ReadAllText(ConfigPath));
        Assert.Equal(92, (int)json["toastOpacity"]!);
        Assert.Equal("dark", (string?)json["toastTheme"]);
        Assert.Equal(42, (int)json["other"]!);
        Assert.False((bool)json["enableToast"]!);
    }

    [Theory]
    [InlineData("{\"toastOpacity\":\"90\",\"toastTheme\":7}")]
    [InlineData("{\"toastOpacity\":12.5,\"toastTheme\":\"neon\"}")]
    [InlineData("{\"toastTheme\":\"auto\"}")]   // a legacy saved "auto" (Q11-Toast)
    [InlineData("broken json")]
    public void Unusable_values_use_the_defaults_without_clobbering_the_file(string text)
    {
        File.WriteAllText(ConfigPath, text);
        Assert.Equal(80, PluginSettings.LoadToastOpacity());
        Assert.Equal("light", PluginSettings.LoadToastTheme());
        if (text == "broken json")
        {
            Assert.False(PluginSettings.SaveToastTheme("dark"));
            Assert.False(PluginSettings.SaveToastOpacity(90));
            Assert.Equal(text, File.ReadAllText(ConfigPath));
        }
    }

    [Fact]
    public void Drag_is_on_unless_the_file_turns_it_off()
    {
        Assert.True(PluginSettings.LoadToastPosition().DragEnabled);   // no file
        File.WriteAllText(ConfigPath, "{\"toastDragEnabled\":false}");
        Assert.False(PluginSettings.LoadToastPosition().DragEnabled);
        File.WriteAllText(ConfigPath, "{\"toastDragEnabled\":\"false\"}");   // not a boolean: the default
        Assert.True(PluginSettings.LoadToastPosition().DragEnabled);
        Assert.True(new ToastPositionOptions().DragEnabled);
    }

    [Fact]
    public void Reports_window_state_round_trips_under_reportsWindow_and_keeps_other_preferences()
    {
        File.WriteAllText(ConfigPath, "{\"toastTheme\":\"dark\",\"other\":42}");
        Assert.Equal(ReportsWindowMode.Wide, PluginSettings.LoadReportsWindow().Mode);   // nothing saved yet
        var state = new ReportsWindowState(ReportsWindowMode.Compact,
            new ReportsWindowBounds(10, 20, 900, 600), new ReportsWindowBounds(-1200, 40, 380, 700), 125);
        Assert.True(PluginSettings.SaveReportsWindow(state));

        var loaded = PluginSettings.LoadReportsWindow();
        Assert.Equal(ReportsWindowMode.Compact, loaded.Mode);
        Assert.Equal(125, loaded.TextScale);
        Assert.Equal((10d, 20d, 900d, 600d), (loaded.Wide!.Left, loaded.Wide.Top, loaded.Wide.Width, loaded.Wide.Height));
        Assert.Equal((-1200d, 40d, 380d, 700d), (loaded.Compact!.Left, loaded.Compact.Top, loaded.Compact.Width, loaded.Compact.Height));
        var json = JObject.Parse(File.ReadAllText(ConfigPath));
        Assert.Equal("compact", (string?)json["reportsWindow"]!["mode"]);
        Assert.Equal("dark", (string?)json["toastTheme"]);
        Assert.Equal(42, (int)json["other"]!);
    }

    [Theory]
    [InlineData("{\"reportsWindow\":{\"mode\":7,\"wide\":{\"left\":\"10\",\"top\":0,\"width\":900,\"height\":600},\"textScale\":33}}")]
    [InlineData("{\"reportsWindow\":{\"compact\":{\"left\":0,\"top\":0,\"width\":-5,\"height\":600}}}")]
    [InlineData("{\"reportsWindow\":[]}")]
    [InlineData("broken json")]
    public void Unusable_reports_window_state_reads_as_the_default_placement(string text)
    {
        File.WriteAllText(ConfigPath, text);
        var loaded = PluginSettings.LoadReportsWindow();
        Assert.Equal(ReportsWindowMode.Wide, loaded.Mode);
        Assert.Null(loaded.Wide);
        Assert.Null(loaded.Compact);
        Assert.Equal(ReportsTextScale.Default, loaded.TextScale);
        if (text == "broken json")
        {
            Assert.False(PluginSettings.SaveReportsWindow(new ReportsWindowState()));
            Assert.Equal(text, File.ReadAllText(ConfigPath));
        }
    }
}
