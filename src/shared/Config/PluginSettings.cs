using System;
using System.IO;
using Bimwright.Nwd.Shared.Reports;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Config;

/// <summary>
/// Plug-in settings at %LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json.
/// BIMWRIGHT_NWD_ENABLE_TOAST wins enableToast at the next launch.
/// </summary>
public static class PluginSettings
{
    public const string EnvEnableToast = "BIMWRIGHT_NWD_ENABLE_TOAST";
    public const string EnvRecordCalls = "BIMWRIGHT_NWD_RECORD_CALLS";
    public const string EnvDisableUpdateCheck = "BIMWRIGHT_DISABLE_UPDATE_CHECK";
    public const bool DefaultEnableToast = true;
    public const bool DefaultRecordCalls = false;
    public const int DefaultToastIdleSeconds = 20;
    public const bool DefaultShowBranding = false;
    public static readonly int[] ToastIdleChoices = { 10, 20, 30, 60 };

    /// <summary>Test hook: redirect the settings file to a fixture path.</summary>
    internal static string? FilePathOverride { get; set; }

    public static string DefaultFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bimwright", "nwd-mcp", "nwdmcp.config.json");

    internal static string FilePath
    {
        get
        {
            var path = FilePathOverride;
            if (path == null || path.Trim().Length == 0)
                return DefaultFilePath;
            return path;
        }
    }

    public static bool LoadToastEnabled()
    {
        var env = ParseBool(Environment.GetEnvironmentVariable(EnvEnableToast));
        if (env.HasValue)
            return env.Value;

        return ReadEnableToast(FilePath) ?? DefaultEnableToast;
    }

    public static bool ToastSetByEnvironment => ParseBool(Environment.GetEnvironmentVariable(EnvEnableToast)).HasValue;

    public static int NormalizeToastIdleSeconds(int seconds)
    {
        for (var i = 0; i < ToastIdleChoices.Length; i++)
        {
            if (ToastIdleChoices[i] == seconds)
                return seconds;
        }
        return DefaultToastIdleSeconds;
    }

    public static int LoadToastIdleSeconds()
    {
        var file = ReadToastIdleSeconds(FilePath);
        return file.HasValue ? NormalizeToastIdleSeconds(file.Value) : DefaultToastIdleSeconds;
    }

    public static bool LoadShowBranding()
    {
        return ReadShowBranding(FilePath) ?? DefaultShowBranding;
    }

    /// <summary>toastOpacity: glass opacity 50-100 % in 2 % steps; missing or not a number means 80 (Q11-Toast).</summary>
    public static int LoadToastOpacity()
    {
        return ReadInt(ReadKey(FilePath, "toastOpacity")) is { } percent
            ? PreferenceValues.ToastOpacityPercent(percent) : PreferenceValues.DefaultToastOpacityPercent;
    }

    public static bool SaveToastOpacity(int percent)
    {
        var normalized = PreferenceValues.ToastOpacityPercent(percent);
        return TryUpdate(root => root["toastOpacity"] = normalized);
    }

    /// <summary>
    /// toastTheme: "light" (default) or "dark", for the toast and the Reports window. A legacy "auto", an empty or
    /// unknown value reads as "light" without an error (Q11-Toast).
    /// </summary>
    public static string LoadToastTheme()
    {
        var value = ReadKey(FilePath, "toastTheme");
        return PreferenceValues.ToastTheme(value?.Type == JTokenType.String ? (string?)value : null);
    }

    public static bool SaveToastTheme(string theme)
    {
        var normalized = PreferenceValues.ToastTheme(theme);
        return TryUpdate(root => root["toastTheme"] = normalized);
    }

    /// <summary>Used only for a call from a gateway too old to send its own call-log choice; there is no switch for it.</summary>
    public static bool LoadRecordCalls()
    {
        var env = ParseBool(Environment.GetEnvironmentVariable(EnvRecordCalls));
        if (env.HasValue)
            return env.Value;
        return ReadRecordCalls(FilePath) ?? DefaultRecordCalls;
    }

    /// <summary>
    /// True when GitHub release checks are disabled via <see cref="EnvDisableUpdateCheck"/>
    /// or <c>disableUpdateCheck</c> in <c>nwdmcp.config.json</c> (env overrides JSON; corrupt
    /// JSON or non-boolean value fails closed to disabled).
    /// </summary>
    public static bool LoadDisableUpdateCheck(Func<string, string?>? envLookup = null)
    {
        var lookup = envLookup ?? Environment.GetEnvironmentVariable;
        var env = ParseBool(lookup(EnvDisableUpdateCheck));
        if (env.HasValue)
            return env.Value;
        return ReadDisableUpdateCheck(FilePath) ?? false;
    }

    internal static bool? ReadDisableUpdateCheck(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            var root = JToken.Parse(File.ReadAllText(path)) as JObject;
            if (root == null)
                return true;
            var value = root["disableUpdateCheck"];
            if (value == null || value.Type == JTokenType.Null)
                return null;
            if (value.Type == JTokenType.Boolean)
                return value.Value<bool>();
            return true;
        }
        catch
        {
            return true;
        }
    }

    public static bool SaveEnableToast(bool enabled)
    {
        return TryUpdate(root => root["enableToast"] = enabled);
    }

    /// <summary>Persist toastIdleSeconds. Values outside 10/20/30/60 are stored as 20.</summary>
    public static bool SaveToastIdleSeconds(int seconds)
    {
        var normalized = NormalizeToastIdleSeconds(seconds);
        return TryUpdate(root => root["toastIdleSeconds"] = normalized);
    }

    public static bool SaveShowBranding(bool show)
    {
        return TryUpdate(root => root["showBranding"] = show);
    }

    public static ToastPositionOptions LoadToastPosition()
    {
        try
        {
            if (!File.Exists(FilePath)) return new ToastPositionOptions();
            var root = JObject.Parse(File.ReadAllText(FilePath));
            var offset = root["toastDragOffset"] as JObject;
            double? x = ReadFiniteNumber(offset?["x"]);
            double? y = ReadFiniteNumber(offset?["y"]);
            return new ToastPositionOptions(
                root["toastHorizontalAlign"]?.Type == JTokenType.String && (string?)root["toastHorizontalAlign"] == "right",
                root["toastVerticalAlign"]?.Type == JTokenType.String && (string?)root["toastVerticalAlign"] == "bottom",
                // Drag is on unless the file turns it off (Q11-Toast, rvt-mcp parity).
                root["toastDragEnabled"]?.Type == JTokenType.Boolean ? (bool)root["toastDragEnabled"]! : true, x, y);
        }
        catch { return new ToastPositionOptions(); }
    }

    private static double? ReadFiniteNumber(JToken? token)
    {
        if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) return null;
        try
        {
            var number = token.Value<double>();
            return ToastPositionOptions.Finite(number) ? number : (double?)null;
        }
        catch { return null; }
    }

    public static bool SaveToastPosition(ToastPositionOptions options)
    {
        return TryUpdate(root =>
        {
            root["toastHorizontalAlign"] = options.Right ? "right" : "left";
            root["toastVerticalAlign"] = options.Bottom ? "bottom" : "top";
            root["toastDragEnabled"] = options.DragEnabled;
            if (options.HasOffset)
                root["toastDragOffset"] = new JObject { ["x"] = options.OffsetX.GetValueOrDefault(), ["y"] = options.OffsetY.GetValueOrDefault() };
            else
                root.Remove("toastDragOffset");
        });
    }

    /// <summary>
    /// reportsWindow, read leniently: a mode other than "compact" means wide, invalid bounds are dropped and a
    /// textScale that is not one of the steps means 100.
    /// </summary>
    public static ReportsWindowState LoadReportsWindow()
    {
        var box = ReadKey(FilePath, "reportsWindow") as JObject;
        var mode = box?["mode"];
        var scale = box?["textScale"];
        return new ReportsWindowState(
            mode?.Type == JTokenType.String && (string?)mode == "compact" ? ReportsWindowMode.Compact : ReportsWindowMode.Wide,
            ReadBounds(box?["wide"]), ReadBounds(box?["compact"]),
            ReadInt(scale) ?? ReportsTextScale.Default);
    }

    /// <summary>Writes only reportsWindow; every other key is kept.</summary>
    public static bool SaveReportsWindow(ReportsWindowState? state)
    {
        var value = state ?? new ReportsWindowState();
        static JObject Bounds(ReportsWindowBounds b) =>
            new JObject { ["left"] = b.Left, ["top"] = b.Top, ["width"] = b.Width, ["height"] = b.Height };
        return TryUpdate(root =>
        {
            var box = new JObject { ["mode"] = value.Mode == ReportsWindowMode.Compact ? "compact" : "wide" };
            if (value.Wide != null) box["wide"] = Bounds(value.Wide);
            if (value.Compact != null) box["compact"] = Bounds(value.Compact);
            box["textScale"] = value.TextScale;
            root["reportsWindow"] = box;
        });
    }

    /// <summary>The "From" name the Reports Share dialog last exported with; empty when unset or invalid (BW-REPORT-001 RC-UI-01).</summary>
    public static string LoadReportsShareFrom()
    {
        var token = ReadKey(FilePath, "reportsShareFrom");
        var value = token?.Type == JTokenType.String ? ((string?)token ?? "").Trim() : "";
        return value.Length > 0 && IsValidReportsShareFrom(value) ? value : "";
    }

    /// <summary>Persist only <c>reportsShareFrom</c>; blank removes the key; rejects multi-line or over-80-char values.</summary>
    public static bool SaveReportsShareFrom(string? name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? null : name!.Trim();
        if (trimmed != null && !IsValidReportsShareFrom(trimmed)) return false;
        return TryUpdate(root =>
        {
            if (trimmed == null) root.Remove("reportsShareFrom");
            else root["reportsShareFrom"] = trimmed;
        });
    }

    private static bool IsValidReportsShareFrom(string trimmed)
    {
        if (trimmed.Length > 80) return false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (char.IsControl(c) || c == '\u2028' || c == '\u2029'
                || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                return false;
        }
        return true;
    }

    private static ReportsWindowBounds? ReadBounds(JToken? token)
    {
        var box = token as JObject;
        double? Number(string key) => ReadFiniteNumber(box?[key]);
        if (Number("left") is not { } left || Number("top") is not { } top
            || Number("width") is not { } width || Number("height") is not { } height) return null;
        var bounds = new ReportsWindowBounds(left, top, width, height);
        return bounds.IsValid ? bounds : null;
    }

    /// <summary>The "Pause for today" date ("yyyy-MM-dd"), read from disk on every call so a pause set in another
    /// Navisworks applies here too. Null when missing or not a string.</summary>
    public static string? LoadToastSnoozedDate()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
                return null;
            var value = JObject.Parse(File.ReadAllText(path))["toastSnoozedDate"];
            return value?.Type == JTokenType.String ? (string?)value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Saves the pause date, or removes the key when <paramref name="date"/> is null.</summary>
    public static bool SaveToastSnoozedDate(string? date)
    {
        return TryUpdate(root =>
        {
            if (date == null) root.Remove("toastSnoozedDate");
            else root["toastSnoozedDate"] = date;
        });
    }

    private static readonly object WriteGate = new object();

    private static bool TryUpdate(Action<JObject> mutate)
    {
        lock (WriteGate) return TryUpdateCore(mutate);
    }

    private static bool TryUpdateCore(Action<JObject> mutate)
    {
        var path = FilePath;
        try
        {
            JObject? root = null;
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    try { root = JToken.Parse(text) as JObject; }
                    catch { root = null; }
                    if (root == null)
                        return false;
                }
            }
            root ??= new JObject();
            mutate(root);

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, root.ToString(Newtonsoft.Json.Formatting.Indented, Array.Empty<Newtonsoft.Json.JsonConverter>()));
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static int? ReadToastIdleSeconds(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            return JObject.Parse(File.ReadAllText(path))["toastIdleSeconds"]?.Value<int?>();
        }
        catch
        {
            return null;
        }
    }

    internal static bool? ReadShowBranding(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            return JObject.Parse(File.ReadAllText(path))["showBranding"]?.Value<bool?>();
        }
        catch
        {
            return null;
        }
    }

    internal static bool? ReadRecordCalls(string path)
    {
        return ReadBool(path, "recordCalls");
    }

    internal static bool? ReadEnableToast(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            return JObject.Parse(File.ReadAllText(path))["enableToast"]?.Value<bool?>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A JSON integer that fits an int; anything else (text, fraction, out of range) is null.</summary>
    private static int? ReadInt(JToken? token)
    {
        if (token?.Type != JTokenType.Integer) return null;
        try
        {
            var value = token.Value<long>();
            return value >= int.MinValue && value <= int.MaxValue ? (int)value : (int?)null;
        }
        catch (OverflowException) { return null; }
    }

    private static JToken? ReadKey(string path, string name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            return JObject.Parse(File.ReadAllText(path))[name];
        }
        catch
        {
            return null;
        }
    }

    private static bool? ReadBool(string path, string name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            return JObject.Parse(File.ReadAllText(path))[name]?.Value<bool?>();
        }
        catch
        {
            return null;
        }
    }

    internal static bool? ParseBool(string? raw)
    {
        if (raw == null || raw.Trim().Length == 0)
            return null;
        var text = raw.Trim().ToLowerInvariant();
        switch (text)
        {
            case "1":
            case "true":
            case "yes":
            case "on":
                return true;
            case "0":
            case "false":
            case "no":
            case "off":
                return false;
            default:
                return null;
        }
    }
}
