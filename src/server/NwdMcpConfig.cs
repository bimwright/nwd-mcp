using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

public sealed class NwdMcpConfig
{
    public bool ReadOnly { get; set; }
    public bool EnableSendCode { get; set; } = true;
    public bool EnableCallLog { get; set; }
    public bool EnableToolBaker { get; set; } = true;
    public bool EnableAdaptiveBake { get; set; } = true;
    public bool DisableUpdateCheck { get; set; }
    public int TimeoutMs { get; set; } = 30000;
    public int MaxResponseBytes { get; set; } = 10 * 1024 * 1024;

    // Agent-facing response guard (UTF-8 bytes). Off: no warnings and the budget falls back to
    // MaxResponseBytes, which stays active either way.
    public bool EnableResponseGuard { get; set; } = true;
    public int ResponseWarnBytes { get; set; } = 64 * 1024;
    public int ResponseStrongWarnBytes { get; set; } = 256 * 1024;
    public int ResponseBudgetBytes { get; set; } = 1024 * 1024;

    public const int DefaultSpillRetentionHours = 36;
    public const int MaxSpillRetentionHours = 24 * 365;
    /// <summary>Hours a spill file is kept. A missing or invalid value (outside 1..8760) uses 36.</summary>
    public int SpillRetentionHours { get; set; } = DefaultSpillRetentionHours;

    public string? TargetId { get; set; }
    public List<string> Toolsets { get; set; } = new();

    private static string DataDirectory => Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } root
            ? root : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Bimwright", "nwd-mcp");
    public string DescriptorDirectory { get; set; } = DataDirectory;
    public string BakeDirectory { get; set; } = Path.Combine(DataDirectory, "baked");
    /// <summary>Saved agent reports (nwd_report_task_result, family contract FC-RPT-04).</summary>
    public string ReportDirectory { get; set; } = Path.Combine(DataDirectory, "reports");
    /// <summary>Saved send_code modules (owner decision Q9 9.2), one JSON file per module.</summary>
    public string ModuleDirectory { get; set; } = Path.Combine(DataDirectory, "modules");
    /// <summary>User-saved MCP skills (owner decision Q9 9.3): skills\&lt;name&gt;\SKILL.md.</summary>
    public string SkillDirectory { get; set; } = Path.Combine(DataDirectory, "skills");

    public static NwdMcpConfig Load(string[] args)
    {
        var config = new NwdMcpConfig();
        // Shared opt-out in %LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json (lowest; overridden by --config, env, CLI).
        var sharedOptOut = ReadSharedDisableUpdateCheck(Path.Combine(config.DescriptorDirectory, "nwdmcp.config.json"));
        if (sharedOptOut.HasValue) config.DisableUpdateCheck = sharedOptOut.Value;
        ApplyJson(config, args);   // lowest precedence
        ApplyEnv(config);          // middle
        ApplyCli(config, args);    // highest
        config.ValidateResponseLimits();
        if (config.TimeoutMs < 1)
            throw new ArgumentException($"timeoutMs must be a positive number of milliseconds (got {config.TimeoutMs}).");
        return config;
    }

    private static bool? ReadSharedDisableUpdateCheck(string path)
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

    /// <summary>Thresholds must be integers >= 1024 ordered warn &lt;= strong &lt;= budget &lt;= max.</summary>
    public void ValidateResponseLimits()
    {
        if (ResponseWarnBytes < 1024 || ResponseStrongWarnBytes < 1024 || ResponseBudgetBytes < 1024 || MaxResponseBytes < 1024
            || ResponseWarnBytes > ResponseStrongWarnBytes
            || ResponseStrongWarnBytes > ResponseBudgetBytes
            || ResponseBudgetBytes > MaxResponseBytes)
            throw new ArgumentException(
                "Response limits must be integers >= 1024 ordered responseWarnBytes <= responseStrongWarnBytes <= responseBudgetBytes <= maxResponseBytes " +
                $"(got {ResponseWarnBytes}, {ResponseStrongWarnBytes}, {ResponseBudgetBytes}, {MaxResponseBytes}).");
    }

    internal static int NormalizeSpillRetentionHours(string? text)
        => int.TryParse(text?.Trim(), out var hours) && hours >= 1 && hours <= MaxSpillRetentionHours
            ? hours : DefaultSpillRetentionHours;

    // --- precedence layer 1: JSON file (via --config <path>) ---
    private static void ApplyJson(NwdMcpConfig c, string[] args)
    {
        var path = ConfigPath(args);
        if (path is null) return;
        if (!File.Exists(path)) throw new ArgumentException($"--config file '{path}' does not exist.");
        var o = JObject.Parse(File.ReadAllText(path));
        foreach (var property in o.Properties())
            if (!JsonKeys.Contains(property.Name, StringComparer.Ordinal))
                throw new ArgumentException(UnknownJsonKey(property.Name));
        if (o["readOnly"] is { } ro) c.ReadOnly = JsonBool("readOnly", ro);
        if (o["enableSendCode"] is { } sc) c.EnableSendCode = JsonBool("enableSendCode", sc);
        if (o["enableCallLog"] is { } cl) c.EnableCallLog = JsonBool("enableCallLog", cl);
        if (o["enableToolBaker"] is { } tb) c.EnableToolBaker = JsonBool("enableToolBaker", tb);
        if (o["enableAdaptiveBake"] is { } ab) c.EnableAdaptiveBake = JsonBool("enableAdaptiveBake", ab);
        if (o["disableUpdateCheck"] is { } du) c.DisableUpdateCheck = JsonBool("disableUpdateCheck", du);
        if (o["timeoutMs"] is { } tm) c.TimeoutMs = JsonInt("timeoutMs", tm);
        if (o["maxResponseBytes"] is { } mb) c.MaxResponseBytes = JsonInt("maxResponseBytes", mb);
        if (o["enableResponseGuard"] is { } rg) c.EnableResponseGuard = JsonBool("enableResponseGuard", rg);
        if (o["responseWarnBytes"] is { } rw) c.ResponseWarnBytes = JsonInt("responseWarnBytes", rw);
        if (o["responseStrongWarnBytes"] is { } rs) c.ResponseStrongWarnBytes = JsonInt("responseStrongWarnBytes", rs);
        if (o["responseBudgetBytes"] is { } rb) c.ResponseBudgetBytes = JsonInt("responseBudgetBytes", rb);
        if (o["spillRetentionHours"] is { } sr) c.SpillRetentionHours = NormalizeSpillRetentionHours(sr.ToString());
        if (o["target"] is { } tg) c.TargetId = tg is JContainer
            ? throw new ArgumentException($"config key 'target' must be a string (got {tg.ToString(Formatting.None)}).")
            : tg.Value<string>();
        if (o["toolsets"] is { } ts) c.Toolsets = KnownToolsetList("config key 'toolsets'", JsonStrings("toolsets", ts));
    }

    private static readonly string[] JsonKeys =
    {
        "readOnly", "enableSendCode", "enableCallLog", "enableToolBaker", "enableAdaptiveBake", "disableUpdateCheck", "timeoutMs",
        "maxResponseBytes", "enableResponseGuard", "responseWarnBytes", "responseStrongWarnBytes", "responseBudgetBytes",
        "spillRetentionHours", "target", "toolsets",
    };

    private static string UnknownJsonKey(string key)
    {
        var near = JsonKeys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        return near is not null
            ? $"unknown config key '{key}' (did you mean '{near}'?)."
            : $"unknown config key '{key}'. Keys are {string.Join(", ", JsonKeys)}.";
    }

    // A JSON boolean, or a string "true"/"false".
    private static bool JsonBool(string key, JToken token)
    {
        if (token.Type == JTokenType.Boolean) return token.Value<bool>();
        if (token.Type == JTokenType.String && bool.TryParse(token.Value<string>(), out var b)) return b;
        throw new ArgumentException($"config key '{key}' must be true or false (got {token.ToString(Formatting.None)}).");
    }

    // A JSON integer, or a string that holds one, within the range of int.
    private static int JsonInt(string key, JToken token)
    {
        if (token.Type is JTokenType.Integer or JTokenType.String
            && int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new ArgumentException($"config key '{key}' must be an integer (got {token.ToString(Formatting.None)}).");
    }

    private static List<string> JsonStrings(string key, JToken token)
    {
        if (token is JArray array && array.All(x => x.Type == JTokenType.String))
            return array.Select(x => x.Value<string>()!).ToList();
        throw new ArgumentException($"config key '{key}' must be an array of strings (got {token.ToString(Formatting.None)}).");
    }

    // --- precedence layer 2: environment variables ---
    private static void ApplyEnv(NwdMcpConfig c)
    {
        if (Bool("BIMWRIGHT_NWD_READ_ONLY") is { } ro) c.ReadOnly = ro;
        if (Bool("BIMWRIGHT_NWD_ENABLE_SEND_CODE") is { } sc) c.EnableSendCode = sc;
        if (Bool("BIMWRIGHT_NWD_ENABLE_CALL_LOG") is { } cl) c.EnableCallLog = cl;
        if (Bool("BIMWRIGHT_NWD_ENABLE_TOOLBAKER") is { } tb) c.EnableToolBaker = tb;
        if (Bool("BIMWRIGHT_NWD_ENABLE_ADAPTIVE_BAKE") is { } ab) c.EnableAdaptiveBake = ab;
        if (Bool("BIMWRIGHT_DISABLE_UPDATE_CHECK") is { } du) c.DisableUpdateCheck = du;
        if (Int("BIMWRIGHT_NWD_TIMEOUT_MS") is { } tm) c.TimeoutMs = tm;
        if (Int("BIMWRIGHT_NWD_MAX_RESPONSE_BYTES") is { } mb) c.MaxResponseBytes = mb;
        if (Bool("BIMWRIGHT_NWD_ENABLE_RESPONSE_GUARD") is { } rg) c.EnableResponseGuard = rg;
        if (Int("BIMWRIGHT_NWD_RESPONSE_WARN_BYTES") is { } rw) c.ResponseWarnBytes = rw;
        if (Int("BIMWRIGHT_NWD_RESPONSE_STRONG_WARN_BYTES") is { } rs) c.ResponseStrongWarnBytes = rs;
        if (Int("BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES") is { } rb) c.ResponseBudgetBytes = rb;
        var sr = Environment.GetEnvironmentVariable("BIMWRIGHT_NWD_SPILL_RETENTION_HOURS");
        if (!string.IsNullOrWhiteSpace(sr)) c.SpillRetentionHours = NormalizeSpillRetentionHours(sr);
        var tg = Environment.GetEnvironmentVariable("BIMWRIGHT_NWD_TARGET");
        if (!string.IsNullOrWhiteSpace(tg)) c.TargetId = tg;
        var ts = Environment.GetEnvironmentVariable("BIMWRIGHT_NWD_TOOLSETS");
        if (!string.IsNullOrWhiteSpace(ts)) c.Toolsets = KnownToolsetList("BIMWRIGHT_NWD_TOOLSETS", SplitCsv(ts));
    }

    // --- precedence layer 3: CLI flags (highest) ---
    private static void ApplyCli(NwdMcpConfig c, string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--read-only":            c.ReadOnly = NextBool(args, ref i, true); break;
                case "--enable-send-code":     c.EnableSendCode = true; break;
                case "--disable-send-code":    c.EnableSendCode = false; break;
                case "--enable-call-log":      c.EnableCallLog = true; break;
                case "--disable-call-log":     c.EnableCallLog = false; break;
                case "--disable-toolbaker":     c.EnableToolBaker = false; break;
                case "--enable-adaptive-bake":  c.EnableAdaptiveBake = true; break;
                case "--disable-adaptive-bake": c.EnableAdaptiveBake = false; break;
                case "--disable-update-check":  c.DisableUpdateCheck = true; break;
                case "--enable-update-check":   c.DisableUpdateCheck = false; break;
                case "--config":               RequireValue(args, ref i); break;   // applied first, in ApplyJson
                case "--toolsets":             c.Toolsets = KnownToolsetList("--toolsets", SplitCsv(RequireValue(args, ref i))); break;
                case "--target":               c.TargetId = RequireValue(args, ref i); break;
                case "--timeout-ms":           c.TimeoutMs = RequireInt(args, ref i); break;
                case "--max-response-bytes":   c.MaxResponseBytes = RequireInt(args, ref i); break;
                case "--enable-response-guard":  c.EnableResponseGuard = true; break;
                case "--disable-response-guard": c.EnableResponseGuard = false; break;
                case "--response-warn-bytes":        c.ResponseWarnBytes = RequireInt(args, ref i); break;
                case "--response-strong-warn-bytes": c.ResponseStrongWarnBytes = RequireInt(args, ref i); break;
                case "--response-budget-bytes":      c.ResponseBudgetBytes = RequireInt(args, ref i); break;
                case "--spill-retention-hours":      c.SpillRetentionHours = NormalizeSpillRetentionHours(RequireValue(args, ref i)); break;
                case "--help": case "-h": break;   // handled by Program before any configuration is read
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                        throw new ArgumentException(UnknownOption(args[i]));
                    // A token no option took, such as "false" after --enable-send-code, which takes no value.
                    throw new ArgumentException(
                        $"unexpected argument '{args[i]}'. Only --read-only takes true or false; run nwd-mcp --help for the list of options.");
            }
        }
    }

    /// <summary>Every command-line option and its value placeholder (null: no value). --help lists these.</summary>
    internal static readonly (string Flag, string? Value)[] KnownOptions =
    {
        ("--config", "<path>"), ("--read-only", "[true|false]"), ("--toolsets", "<csv>"), ("--target", "<selector>"),
        ("--enable-send-code", null), ("--disable-send-code", null), ("--enable-call-log", null), ("--disable-call-log", null),
        ("--disable-toolbaker", null), ("--enable-adaptive-bake", null), ("--disable-adaptive-bake", null),
        ("--disable-update-check", null), ("--enable-update-check", null),
        ("--timeout-ms", "<n>"), ("--max-response-bytes", "<n>"), ("--enable-response-guard", null), ("--disable-response-guard", null),
        ("--response-warn-bytes", "<n>"), ("--response-strong-warn-bytes", "<n>"), ("--response-budget-bytes", "<n>"),
        ("--spill-retention-hours", "<n>"), ("--help", null),
    };

    internal static bool WantsHelp(string[] args) => args.Any(a => a is "--help" or "-h");

    internal static string Usage(string version)
    {
        var lines = new List<string>
        {
            $"nwd-mcp {version} - MCP gateway (stdio) for Autodesk Navisworks Manage 2022-2027.",
            "Usage: nwd-mcp [options]   (a value goes in the next argument: --flag value)",
            "Options:",
        };
        lines.AddRange(KnownOptions.Select(o => "  " + o.Flag + (o.Value is null ? "" : " " + o.Value)));
        lines.Add("Precedence: options > BIMWRIGHT_NWD_* environment variables > --config file.");
        lines.Add("Details: https://github.com/bimwright/nwd-mcp/blob/master/docs/configuration.md");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string UnknownOption(string token)
    {
        var known = KnownOptions.FirstOrDefault(o => Loose(o.Flag) == Loose(token)).Flag;
        if (known is null) return $"unknown option '{token}'. Run nwd-mcp --help for the list of options.";
        return token.Contains('=')
            ? $"unknown option '{token}'. Use '{known}' (a value goes in the next argument: --flag value)."
            : $"unknown option '{token}' (did you mean '{known}'?).";

        // Compare without leading dashes, case, "=value", '-' and '_'.
        static string Loose(string flag)
        {
            var name = flag.Split('=')[0].TrimStart('-');
            return name.Replace("-", "").Replace("_", "").ToLowerInvariant();
        }
    }

    // D5(b): a list with no known toolset started a gateway with no tools. Unknown names next to a known one are
    // still dropped by ToolsetFilter, as in the other gateways.
    private static List<string> KnownToolsetList(string source, List<string> names)
    {
        if (names.Any(n => string.Equals(n, "all", StringComparison.OrdinalIgnoreCase)
                || ToolsetFilter.KnownToolsets.Contains(n, StringComparer.OrdinalIgnoreCase)))
            return names;
        throw new ArgumentException($"{source} '{string.Join(",", names)}' names no known toolset. " +
            $"Known: all, {string.Join(", ", ToolsetFilter.KnownToolsets)}.");
    }

    private static List<string> SplitCsv(string s) =>
        s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string? ConfigPath(string[] a)
    {
        var i = Array.IndexOf(a, "--config");
        return i < 0 ? null : RequireValue(a, ref i);
    }

    /// <summary>The value after the flag at <paramref name="i"/>. A missing value, or a next token that is
    /// itself a flag (starts with "--"), is an error rather than a silently swallowed flag.</summary>
    private static string RequireValue(string[] a, ref int i)
    {
        if (i + 1 >= a.Length || a[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{a[i]} requires a value.");
        return a[++i];
    }

    private static int RequireInt(string[] a, ref int i)
    {
        var flag = a[i];
        var text = RequireValue(a, ref i);
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException($"{flag} requires an integer (got '{text}').");
        return value;
    }
    private static bool NextBool(string[] a, ref int i, bool bareValue)
    {
        if (i + 1 < a.Length && bool.TryParse(a[i + 1], out var b)) { i++; return b; }
        return bareValue;
    }
    // Empty means unset. Any value other than these is an error, not a silent false.
    private static bool? Bool(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v)) return null;
        return v.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => throw new ArgumentException($"{name} must be 1/true/yes/on or 0/false/no/off (got '{v}')."),
        };
    }
    private static int? Int(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v)) return null;
        if (int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return value;
        throw new ArgumentException($"{name} must be an integer (got '{v}').");
    }
}
