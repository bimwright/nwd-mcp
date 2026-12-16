#nullable enable
using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.ToolCatalog
{
    public sealed class ToolCatalogEntry
    {
        public string McpName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? FullDescriptionEn { get; set; }
        public string? ParametersSchema { get; set; }
        public string Source { get; set; } = "built-in";
        public int? TimeoutSeconds { get; set; }
    }

    public enum ToolCatalogStatus
    {
        Empty,
        Current,
        Invalid
    }

    /// <summary>
    /// Last tool catalog pushed by the MCP server. nwd-mcp opens a short-lived TCP
    /// connection per command, so this store outlives individual connections until
    /// the transport server disposes.
    /// </summary>
    public static class ToolCatalogStore
    {
        public const int MaxFullDescriptionLength = 4096;
        private static readonly object Gate = new object();
        private static ToolCatalogEntry[] _tools = Array.Empty<ToolCatalogEntry>();
        private static string? _lastError;

        private static readonly Dictionary<string, string> WireToMcpAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["apply_bake"] = "nwd_accept_bake_suggestion",
                ["nwd_apply_bake"] = "nwd_accept_bake_suggestion"
            };

        public static event EventHandler? Changed;

        public static ToolCatalogStatus Status
        {
            get { lock (Gate) return _status; }
        }
        private static ToolCatalogStatus _status = ToolCatalogStatus.Empty;

        public static string? Error
        {
            get { lock (Gate) return _lastError; }
        }

        public static ToolCatalogEntry[] Snapshot()
        {
            lock (Gate)
                return (ToolCatalogEntry[])_tools.Clone();
        }

        /// <summary>
        /// Resolves a plugin wire command name (or MCP tool name) to its current catalog entry.
        /// </summary>
        public static ToolCatalogEntry? FindTool(string? commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
                return null;

            var trimmed = commandName!.Trim();
            string targetName;
            if (WireToMcpAliases.TryGetValue(trimmed, out var alias))
            {
                targetName = alias;
            }
            else if (trimmed.StartsWith("nwd_", StringComparison.OrdinalIgnoreCase))
            {
                targetName = trimmed;
            }
            else
            {
                targetName = "nwd_" + trimmed;
            }

            var stripped = trimmed.StartsWith("nwd_", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(4)
                : trimmed;

            var snapshot = Snapshot();
            for (var i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (string.Equals(entry.McpName, targetName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.McpName, trimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.McpName, stripped, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
            return null;
        }

        /// <summary>Parses and stores a JSON catalog payload. Returns null on success, or an error message.</summary>
        public static string? AcceptJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return SetInvalid("tool catalog payload is empty");
            try
            {
                return AcceptJson(JToken.Parse(json!));
            }
            catch (JsonException)
            {
                return SetInvalid("tool catalog payload is not valid JSON");
            }
        }

        /// <summary>Validates and stores a catalog JToken. Returns null on success, or an error message.</summary>
        public static string? AcceptJson(JToken? parameters)
        {
            var tools = parameters?["tools"] as JArray;
            if (tools == null)
                return SetInvalid("tool catalog is missing a tools array");

            var parsed = new List<ToolCatalogEntry>(tools.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in tools)
            {
                if (item is not JObject obj)
                    return SetInvalid("tool catalog contains a non-object entry");

                var rawName = ReadString(obj, "mcp_name") ?? ReadString(obj, "name");
                if (string.IsNullOrWhiteSpace(rawName))
                    return SetInvalid("tool catalog contains an empty tool name");
                var name = rawName!.Trim();
                if (!seen.Add(name))
                    return SetInvalid("tool catalog contains a duplicate tool name: " + name);

                int? timeout = null;
                var timeoutToken = obj["timeout_seconds"];
                if (timeoutToken != null && timeoutToken.Type != JTokenType.Null)
                {
                    if (timeoutToken.Type != JTokenType.Integer)
                        return SetInvalid("tool catalog timeout_seconds must be an integer");
                    timeout = timeoutToken.Value<int>();
                }

                var source = ReadString(obj, "source");
                if (!string.Equals(source, "built-in", StringComparison.Ordinal)
                    && !string.Equals(source, "baked", StringComparison.Ordinal))
                    source = "built-in";

                string? fullDescription = null;
                var fullToken = obj["full_description_en"];
                if (fullToken != null && fullToken.Type != JTokenType.Null)
                {
                    if (fullToken.Type != JTokenType.String)
                        return SetInvalid("tool catalog full_description_en must be a string");
                    var rawFull = fullToken.Value<string>();
                    if (!string.IsNullOrWhiteSpace(rawFull))
                    {
                        if (ScalarLength(rawFull!) > MaxFullDescriptionLength)
                            return SetInvalid("tool catalog full_description_en exceeds 4096 Unicode scalar values");
                        fullDescription = rawFull;
                    }
                }

                var description = ReadString(obj, "description") ?? ReadString(obj, "short_description_en") ?? string.Empty;

                string? parametersSchema = null;
                var schemaToken = obj["parameters_schema"];
                if (schemaToken is JObject schemaObj)
                    parametersSchema = JsonConvert.SerializeObject(schemaObj, Formatting.None);
                else if (schemaToken != null && schemaToken.Type == JTokenType.String)
                    parametersSchema = schemaToken.Value<string>();

                parsed.Add(new ToolCatalogEntry
                {
                    McpName = name,
                    Description = description,
                    FullDescriptionEn = fullDescription,
                    ParametersSchema = parametersSchema,
                    Source = source!,
                    TimeoutSeconds = timeout
                });
            }

            parsed.Sort((a, b) => string.Compare(a.McpName, b.McpName, StringComparison.OrdinalIgnoreCase));
            lock (Gate)
            {
                _tools = parsed.ToArray();
                _status = ToolCatalogStatus.Current;
                _lastError = null;
            }
            NotifyChanged();
            return null;
        }

        public static void Clear()
        {
            lock (Gate)
            {
                _tools = Array.Empty<ToolCatalogEntry>();
                _status = ToolCatalogStatus.Empty;
                _lastError = null;
            }
            NotifyChanged();
        }

        private static string SetInvalid(string error)
        {
            lock (Gate)
            {
                _tools = Array.Empty<ToolCatalogEntry>();
                _status = ToolCatalogStatus.Invalid;
                _lastError = error;
            }
            NotifyChanged();
            return error;
        }

        private static string? ReadString(JObject obj, string key)
        {
            var token = obj[key];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        public static int ScalarLength(string value)
        {
            if (string.IsNullOrEmpty(value)) return 0;
            var count = 0;
            for (var i = 0; i < value.Length; i++, count++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    i++;
            }
            return count;
        }

        private static void NotifyChanged()
        {
            var handler = Changed;
            if (handler == null) return;
            foreach (EventHandler subscriber in handler.GetInvocationList())
            {
                try { subscriber(null, EventArgs.Empty); } catch { }
            }
        }
    }
}
