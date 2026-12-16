using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Logging;

/// <summary>
/// One JSON line per tool call when recording is on. Off writes nothing.
/// send_code stores the script length and SHA-256, not the source; so do saved code modules (also inside a send_code
/// request) and user skills (Q9). A listed module's source is left out of the logged result.
/// </summary>
public static class NwdCallLog
{
    public const string FileName = "mcp-calls.jsonl";
    private const int MaxParamsLength = 4000;
    private const int MaxResultLength = 4000;
    private const int MaxErrorLength = 2000;
    private static int _enabled;

    /// <summary>Test hook. Unset uses %LOCALAPPDATA%\Bimwright\nwd-mcp.</summary>
    internal static string? DirectoryOverride { get; set; }

    public static bool Enabled => Volatile.Read(ref _enabled) == 1;

    public static void SetEnabled(bool enabled)
    {
        Volatile.Write(ref _enabled, enabled ? 1 : 0);
    }

    /// <summary>Retention is independent of recording; disabled Record calls remain no-ops.</summary>
    public static void Maintain()
    {
        try { BoundedLogFile.Maintain(DirectoryPath); }
        catch { } // Logging maintenance cannot prevent host or gateway startup.
    }

    public static string DirectoryPath
    {
        get
        {
            var path = DirectoryOverride;
            if (path == null || path.Trim().Length == 0)
            {
                return Path.Combine(
                    Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } root
                        ? root : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Bimwright", "nwd-mcp");
            }
            return path;
        }
    }

    public static void Record(string? command, string? paramsJson, bool ok, long durationMs, string? error, string? resultJson,
        bool? enabled = null, string fileName = FileName)
    {
        if (!(enabled ?? Enabled) || command == null || command.Trim().Length == 0)
            return;
        try
        {
            var entry = new JObject
            {
                ["timestamp"] = DateTime.UtcNow.ToString("o"),
                ["tool"] = command,
                ["ok"] = ok,
                ["duration_ms"] = durationMs,
                ["error"] = Truncate(Redact(error), MaxErrorLength),
                ["params"] = SafeParams(command, paramsJson),
                ["result"] = Truncate(Redact(SafeResult(command, resultJson)), MaxResultLength)
            };
            var dir = DirectoryPath;
            var path = Path.Combine(dir, fileName);
            var line = JsonConvert.SerializeObject(entry, Formatting.None) + "\n";
            BoundedLogFile.Append(path, line);
        }
        catch
        {
        }
    }

    internal static JToken SafeParams(string command, string? paramsJson)
        => SafeParams(command, paramsJson, MaxParamsLength);

    internal static JToken SafeParams(string command, string? paramsJson, int maxLength)
    {
        var cap = maxLength < 0 ? 0 : maxLength;
        if (paramsJson == null || paramsJson.Trim().Length == 0)
            return JValue.CreateNull();
        JObject? obj = null;
        try { obj = JToken.Parse(paramsJson) as JObject; }
        catch { obj = null; }
        if (obj == null)
            return TextToken(Truncate(paramsJson, cap));

        if (string.Equals(command, "send_code", StringComparison.Ordinal) ||
            string.Equals(command, "nwd_send_code", StringComparison.Ordinal))
        {
            var code = obj["code"]?.Type == JTokenType.String ? obj["code"]!.Value<string>() : null;
            obj.Remove("code");
            if (code != null)
            {
                obj["code_length"] = code.Length;
                obj["code_sha256"] = Sha256Hex(code);
            }
            // rvt-mcp parity: script data is kept as its size and hash, never its values.
            foreach (var key in new[] { "data", "data_json" })
            {
                var data = obj[key];
                if (data == null) continue;
                obj.Remove(key);
                if (data.Type == JTokenType.Null) continue;
                var dataText = data.Type == JTokenType.String ? data.Value<string>()! : JsonConvert.SerializeObject(data, Formatting.None);
                obj[key + "_bytes"] = Encoding.UTF8.GetByteCount(dataText);
                obj[key + "_sha256"] = Sha256Hex(dataText);
            }
            // Q9: resolved modules keep their name and hash, never their source.
            if (obj["resolved_modules"] is JArray modules)
                foreach (var module in modules.OfType<JObject>())
                    HashText(module, "code");
        }
        else if (string.Equals(command, "nwd_save_code_module", StringComparison.Ordinal))
        {
            HashText(obj, "code");
            RedactText(obj, "description");
        }
        else if (string.Equals(command, "nwd_save_skill", StringComparison.Ordinal))
        {
            HashText(obj, "content");
            RedactText(obj, "description");
        }

        var text = JsonConvert.SerializeObject(obj, Formatting.None);
        if (text.Length <= cap)
            return obj;
        return TextToken(Truncate(text, cap));
    }

    /// <summary>Replaces a text field with its length and SHA-256.</summary>
    private static void HashText(JObject obj, string key)
    {
        if (obj[key] is not { } token) return;
        obj.Remove(key);
        if (token.Type != JTokenType.String) return;
        var text = token.Value<string>()!;
        obj[key + "_length"] = text.Length;
        obj[key + "_sha256"] = Sha256Hex(text);
    }

    private static void RedactText(JObject obj, string key)
    {
        if (obj[key]?.Type == JTokenType.String) obj[key] = Redact(obj[key]!.Value<string>());
    }

    /// <summary>nwd_list_code_modules with include_code: the logged result keeps each module's hash, not its source (rvt-mcp CodeModuleAudit).</summary>
    internal static string? SafeResult(string command, string? resultJson)
    {
        if (resultJson == null || !string.Equals(command, "nwd_list_code_modules", StringComparison.Ordinal)) return resultJson;
        try
        {
            if (JToken.Parse(resultJson) is not JObject obj || obj["modules"] is not JArray modules) return resultJson;
            foreach (var row in modules.OfType<JObject>())
                if (row.Remove("code")) row["code_omitted"] = true;
            return obj.ToString(Formatting.None);
        }
        catch (JsonException) { return "{\"module_result_omitted\":true}"; }
    }

    /// <summary>rvt-mcp parity: errors and results are logged with secrets masked and Windows paths replaced by &lt;path&gt;.</summary>
    internal static string? Redact(string? text) => Bimwright.Nwd.Shared.Security.TextRedactor.Redact(text);

    private static JToken TextToken(string? value)
    {
        return value == null ? JValue.CreateNull() : new JValue(value);
    }

    private static string Sha256Hex(string text)
    {
        using (var sha = SHA256.Create())
        {
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
            var builder = new StringBuilder(bytes.Length * 2);
            for (var i = 0; i < bytes.Length; i++)
                builder.Append(bytes[i].ToString("x2"));
            return builder.ToString();
        }
    }

    private static string? Truncate(string? value, int max)
    {
        if (value == null || value.Length <= max)
            return value;
        return value.Substring(0, max) + "…[truncated, " + value.Length + " chars]";
    }
}
