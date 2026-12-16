using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Bimwright.Nwd.Shared.ToolCatalog;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

/// <summary>
/// Builds the plugin tool-catalog payload from the [McpServerTool] methods registered
/// for this gateway configuration, including normalized descriptions and parameter JSON Schemas.
/// </summary>
public static class ToolCatalogBuilder
{
    public const int DefaultTimeoutSeconds = 30;
    public const int FileOperationTimeoutSeconds = 300;
    public const int MaxShortDescriptionLength = 160;
    public const int MaxFullDescriptionLength = ToolCatalogStore.MaxFullDescriptionLength;

    private static readonly NullabilityInfoContext Nullability = new();

    internal static JObject Build(NwdMcpConfig config)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        var methods = Program.ResolveToolMethodsForRegistration(config);
        var defaultTimeoutSeconds = Math.Max(1, config.TimeoutMs / 1000);
        return BuildFromMethods(methods, defaultTimeoutSeconds);
    }

    public static JObject Build(
        IEnumerable<Type> toolTypes,
        bool enableSendCode = true,
        bool readOnly = false,
        bool enableAdaptiveBake = true,
        int defaultTimeoutSeconds = DefaultTimeoutSeconds)
    {
        var methods = new List<MethodInfo>();
        if (toolTypes != null)
        {
            foreach (var type in toolTypes.Where(t => t != null).Distinct())
            {
                if (!enableSendCode && type == typeof(Tools.CodeTools))
                    continue;
                foreach (var method in Program.ToolMethods(type))
                {
                    if (readOnly && !Program.IsReadOnlyTool(method))
                        continue;
                    if (!enableAdaptiveBake && Program.IsAdaptiveBakeTool(method))
                        continue;
                    methods.Add(method);
                }
            }
        }
        return BuildFromMethods(methods, defaultTimeoutSeconds);
    }

    private static JObject BuildFromMethods(IEnumerable<MethodInfo> methods, int defaultTimeoutSeconds)
    {
        var tools = new List<JObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var method in methods)
        {
            var tool = method.GetCustomAttribute<McpServerToolAttribute>();
            if (tool == null || string.IsNullOrWhiteSpace(tool.Name))
                continue;
            if (!seen.Add(tool.Name))
                continue;

            var rawDescription = method.GetCustomAttribute<DescriptionAttribute>()?.Description;
            var shortDescription = NormalizeDescription(rawDescription, MaxShortDescriptionLength) ?? "Navisworks MCP tool.";
            var fullDescription = NormalizeDescription(rawDescription, MaxFullDescriptionLength);

            var timeoutSeconds = tool.Name is "nwd_open_file" or "nwd_import_model"
                ? Math.Max(defaultTimeoutSeconds, FileOperationTimeoutSeconds)
                : Math.Max(1, defaultTimeoutSeconds);

            var entry = new JObject
            {
                ["mcp_name"] = tool.Name,
                ["name"] = tool.Name,
                ["description"] = shortDescription,
                ["source"] = "built-in",
                ["timeout_seconds"] = timeoutSeconds
            };
            if (fullDescription != null)
                entry["full_description_en"] = fullDescription;
            entry["parameters_schema"] = BuildParametersSchema(tool.Name, method);
            tools.Add(entry);
        }

        tools.Sort((a, b) => string.Compare(a.Value<string>("mcp_name"), b.Value<string>("mcp_name"), StringComparison.OrdinalIgnoreCase));
        return new JObject
        {
            ["schema_version"] = 1,
            ["tools"] = new JArray(tools)
        };
    }

    internal static string? NormalizeDescription(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var normalized = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length <= maxLength)
            return normalized;
        var cut = Math.Max(0, maxLength - 1);
        if (cut > 0 && char.IsHighSurrogate(normalized[cut - 1]))
            cut--;
        return normalized.Substring(0, cut).TrimEnd() + "…";
    }

    internal static JObject BuildParametersSchema(MethodInfo? method)
        => BuildParametersSchema(method?.GetCustomAttribute<McpServerToolAttribute>()?.Name, method);

    internal static JObject BuildParametersSchema(string? toolName, MethodInfo? method)
    {
        var properties = new JObject();
        var required = new JArray();

        if (method != null)
        {
            foreach (var param in method.GetParameters())
            {
                if (ShouldSkipParameter(param) || string.IsNullOrEmpty(param.Name))
                    continue;

                var propSchema = BuildParameterSchema(param);
                properties[param.Name] = propSchema;

                if (IsRequiredParameter(param))
                    required.Add(param.Name);
            }
        }

        ApplyWireSchemaOverrides(toolName, properties, required);

        var schema = new JObject
        {
            ["type"] = "object",
            ["properties"] = properties
        };
        if (required.Count > 0)
            schema["required"] = required;
        return schema;
    }

    private static void ApplyWireSchemaOverrides(string? toolName, JObject properties, JArray required)
    {
        switch (toolName)
        {
            case "nwd_send_code":
                RenameProperty(properties, required, "data", "data_json");
                RenameProperty(properties, required, "modules", "resolved_modules");
                if (properties["resolved_modules"] is JObject resolvedModules)
                    resolvedModules["items"] = new JObject { ["type"] = "object" };
                break;

            case "nwd_run_baked_tool":
                AddPropertyIfMissing(properties, "tool_record", "object",
                    "Serialized baked tool definition resolved by the server.");
                break;

            case "nwd_accept_bake_suggestion":
                RenameProperty(properties, required, "desiredName", "tool_name");
                AddPropertyIfMissing(properties, "description", "string",
                    "Human-readable description of the baked tool.");
                AddPropertyIfMissing(properties, "source", "string",
                    "Suggestion origin (for example preset or macro).");
                AddPropertyIfMissing(properties, "output_choice", "string",
                    "Output mode selected when baking the tool.");
                AddPropertyIfMissing(properties, "params_schema", "string",
                    "Serialized JSON Schema for the baked tool's parameters.");
                AddPropertyIfMissing(properties, "handler_tool", "string",
                    "Underlying command executed by the baked tool.");
                AddPropertyIfMissing(properties, "fixed_args", "object",
                    "Default or fixed argument bindings applied by the baked tool.");
                AddArrayPropertyIfMissing(properties, "sequence", "string",
                    "Ordered command sequence for macro-baked tools.");
                AddPropertyIfMissing(properties, "source_code", "string",
                    "Generated C# source compiled for the baked tool.");
                AddPropertyIfMissing(properties, "created_from_suggestion_id", "string",
                    "Originating bake suggestion id.");
                break;

            case "nwd_report_task_result":
                AddPropertyIfMissing(properties, "report_id", "string",
                    "Saved report identifier generated by the server.");
                break;
        }
    }

    private static void RenameProperty(JObject properties, JArray required, string oldName, string newName)
    {
        if (!properties.TryGetValue(oldName, out var schema))
            return;
        properties.Remove(oldName);
        if (!properties.ContainsKey(newName))
            properties[newName] = schema;

        for (var i = 0; i < required.Count; i++)
        {
            if (string.Equals(required[i].Value<string>(), oldName, StringComparison.Ordinal))
                required[i] = new JValue(newName);
        }
    }

    private static void AddPropertyIfMissing(JObject properties, string name, string type, string description)
    {
        if (properties.ContainsKey(name))
            return;
        properties[name] = new JObject
        {
            ["type"] = type,
            ["description"] = description
        };
    }

    private static void AddArrayPropertyIfMissing(JObject properties, string name, string itemType, string description)
    {
        if (properties.ContainsKey(name))
            return;
        properties[name] = new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = itemType },
            ["description"] = description
        };
    }

    private static bool IsRequiredParameter(ParameterInfo param)
    {
        if (param.IsOptional || param.HasDefaultValue)
            return false;
        if (Nullable.GetUnderlyingType(param.ParameterType) != null)
            return false;
        if (!param.ParameterType.IsValueType)
        {
            lock (Nullability)
            {
                if (Nullability.Create(param).ReadState == NullabilityState.Nullable)
                    return false;
            }
        }
        return true;
    }

    private static bool ShouldSkipParameter(ParameterInfo param)
    {
        var type = param.ParameterType;
        if (type == typeof(CancellationToken))
            return true;
        if (typeof(McpServer).IsAssignableFrom(type))
            return true;
        return false;
    }

    private static JObject BuildParameterSchema(ParameterInfo param)
    {
        var schema = BuildTypeSchema(param.ParameterType);
        var description = param.GetCustomAttribute<DescriptionAttribute>()?.Description;
        if (!string.IsNullOrWhiteSpace(description))
            schema["description"] = description;

        if (param.HasDefaultValue && param.DefaultValue != null && !DBNull.Value.Equals(param.DefaultValue))
        {
            var underlying = Nullable.GetUnderlyingType(param.ParameterType) ?? param.ParameterType;
            schema["default"] = underlying.IsEnum
                ? new JValue(param.DefaultValue.ToString())
                : JToken.FromObject(param.DefaultValue);
        }

        return schema;
    }

    private static JObject BuildTypeSchema(Type rawType)
    {
        var type = Nullable.GetUnderlyingType(rawType) ?? rawType;
        var schema = new JObject();

        if (type == typeof(string) || type == typeof(char) || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            schema["type"] = "string";
            return schema;
        }
        if (type == typeof(bool))
        {
            schema["type"] = "boolean";
            return schema;
        }
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
        {
            schema["type"] = "integer";
            return schema;
        }
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            schema["type"] = "number";
            return schema;
        }
        if (type.IsEnum)
        {
            schema["type"] = "string";
            schema["enum"] = new JArray(Enum.GetNames(type));
            return schema;
        }
        if (type == typeof(JsonElement))
        {
            schema["type"] = "any";
            return schema;
        }
        if (TryGetSequenceElementType(type, out var elementType))
        {
            schema["type"] = "array";
            schema["items"] = BuildTypeSchema(elementType);
            return schema;
        }

        schema["type"] = "object";
        return schema;
    }

    private static bool TryGetSequenceElementType(Type type, out Type elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType()!;
            return elementType != null;
        }
        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }
            foreach (var iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    elementType = iface.GetGenericArguments()[0];
                    return true;
                }
            }
        }
        elementType = null!;
        return false;
    }
}
