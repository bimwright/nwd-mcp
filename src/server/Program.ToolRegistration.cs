using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

internal static partial class Program
{
    // TOOL-ALWAYSLOAD (BW-MCP-UPGRADE-001 / TOOL-ALWAYSLOAD-BUDGET): only the 3 startup tools preload;
    // nwd_report_task_result and nwd_send_code stay lazy.
    internal const string AlwaysLoadMetadataKey = "anthropic/alwaysLoad";
    internal const string AntigravityAlwaysLoadMetadataKey = "antigravity/alwaysLoad";
    internal static readonly string[] AlwaysLoadToolNames =
    {
        "nwd_health_check",
        "nwd_list_available_targets",
        "nwd_switch_target",
    };

    internal static readonly (string Name, Type ToolType,
        Func<IMcpServerBuilder, Newtonsoft.Json.Linq.JObject?, IMcpServerBuilder> Register)[] ToolsetRegistrations =
    {
        ("meta", typeof(MetaTools), RegisterMetaToolsWithAlwaysLoad),
        ("files", typeof(FileTools), static (mcp, _) => mcp.WithTools<FileTools>()),
        ("files_write", typeof(FileWriteTools), static (mcp, _) => mcp.WithTools<FileWriteTools>()),
        ("query", typeof(QueryTools), RegisterQueryToolsWithHealthMeta),
        ("selection", typeof(SelectionTools), static (mcp, _) => mcp.WithTools<SelectionTools>()),
        ("selection_write", typeof(SelectionWriteTools), static (mcp, _) => mcp.WithTools<SelectionWriteTools>()),
        ("sets", typeof(SetsTools), static (mcp, _) => mcp.WithTools<SetsTools>()),
        ("clash", typeof(ClashTools), static (mcp, _) => mcp.WithTools<ClashTools>()),
        ("clash_write", typeof(ClashWriteTools), static (mcp, _) => mcp.WithTools<ClashWriteTools>()),
        ("view", typeof(ViewTools), static (mcp, _) => mcp.WithTools<ViewTools>()),
        ("view_write", typeof(ViewWriteTools), static (mcp, _) => mcp.WithTools<ViewWriteTools>()),
        ("visibility", typeof(VisibilityWriteTools), static (mcp, _) => mcp.WithTools<VisibilityWriteTools>()),
        ("code", typeof(CodeTools), static (mcp, _) => mcp.WithTools<CodeTools>()),
        ("toolbaker", typeof(ToolBakerTools), static (mcp, _) => mcp.WithTools<ToolBakerTools>()),
        ("toolbaker_write", typeof(ToolBakerWriteTools), static (mcp, _) => mcp.WithTools<ToolBakerWriteTools>())
    };

    internal static readonly HashSet<string> AdaptiveBakeToolNames = new(StringComparer.Ordinal)
    {
        "nwd_list_bake_suggestions",
        "nwd_create_bake_issue_draft",
        "nwd_accept_bake_suggestion",
        "nwd_dismiss_bake_suggestion",
    };

    /// <summary>
    /// The MCP surface the gateway serves, shared by Program.cs and the protocol tests: the call filter, the toolsets,
    /// the bundled Skills and the opt-in Tasks. <paramref name="taskStore"/> is a test seam; null uses the default store.
    /// </summary>
    internal static IMcpServerBuilder RegisterMcpSurface(IMcpServerBuilder mcp, NwdMcpConfig config, PluginClient pluginClient,
        ResponseBudget responseBudget, ToolCallLog callLog, NwdTaskStore? taskStore = null)
    {
        mcp = ToolArgumentGuard.AddCallFilter(mcp, pluginClient, responseBudget, callLog);
        mcp = RegisterToolsets(mcp, config, pluginClient.GatewayIdentity);
        // SKILL-BUNDLED: generated from the tools registered above, so a skill names only those.
        mcp = NwdSkills.Register(mcp, config);
        // TASK-OPT-IN: only the task tools accept a task, and only when a client opts in; every other call stays synchronous.
        return NwdTaskSupport.Register(mcp, config, taskStore);
    }

    internal static IMcpServerBuilder RegisterToolsets(IMcpServerBuilder mcp, NwdMcpConfig config,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity = null)
        => RegisterToolsets(mcp, ResolveToolTypesForRegistration(config), gatewayIdentity, config.ReadOnly, config.EnableAdaptiveBake);

    internal static IMcpServerBuilder RegisterToolsets(IMcpServerBuilder mcp, IEnumerable<Type> toolTypes,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity = null, bool readOnly = false, bool enableAdaptiveBake = true)
    {
        foreach (var toolType in toolTypes)
        {
            if (readOnly || !enableAdaptiveBake)
            {
                var methods = ToolMethods(toolType)
                    .Where(m => (!readOnly || IsReadOnlyTool(m))
                        && (enableAdaptiveBake || !IsAdaptiveBakeTool(m)));
                mcp = RegisterMethods(mcp, toolType, methods, gatewayIdentity);
            }
            else
            {
                mcp = RegisterToolType(mcp, toolType, gatewayIdentity);
            }
        }

        return mcp;
    }

    /// <summary>
    /// Every tool method that registers for <paramref name="config"/>: the toolset filter, then under --read-only only
    /// tools annotated ReadOnly = true (family contract D10/D11, BW-CK Tool-Annotation: the read-only list equals the
    /// ReadOnly set). Transient UI tools (goto viewpoint, selection) stay; nwd_switch_target and send_code do not.
    /// Adaptive bake tools are dropped when <see cref="NwdMcpConfig.EnableAdaptiveBake"/> is false.
    /// </summary>
    internal static IReadOnlyList<MethodInfo> ResolveToolMethodsForRegistration(NwdMcpConfig config)
        => ResolveToolTypesForRegistration(config)
            .SelectMany(ToolMethods)
            .Where(m => (!config.ReadOnly || IsReadOnlyTool(m))
                && (config.EnableAdaptiveBake || !IsAdaptiveBakeTool(m)))
            .ToList();

    internal static IEnumerable<MethodInfo> ToolMethods(Type toolType)
        => toolType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null);

    internal static bool IsReadOnlyTool(MethodInfo method)
        => method.GetCustomAttribute<McpServerToolAttribute>()?.ReadOnly == true;

    internal static bool IsAdaptiveBakeTool(MethodInfo method)
        => method.GetCustomAttribute<McpServerToolAttribute>()?.Name is { } name
            && AdaptiveBakeToolNames.Contains(name);

    private static IMcpServerBuilder RegisterToolType(IMcpServerBuilder mcp, Type toolType,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity)
    {
        foreach (var registration in ToolsetRegistrations)
            if (registration.ToolType == toolType)
                return registration.Register(mcp, gatewayIdentity);

        throw new InvalidOperationException("Unsupported MCP tool type: " + toolType.FullName);
    }

    private static IMcpServerBuilder RegisterMetaToolsWithAlwaysLoad(IMcpServerBuilder mcp,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity)
        => RegisterMethods(mcp, typeof(MetaTools), ToolMethods(typeof(MetaTools)), gatewayIdentity);

    private static IMcpServerBuilder RegisterQueryToolsWithHealthMeta(IMcpServerBuilder mcp,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity)
        => RegisterMethods(mcp, typeof(QueryTools), ToolMethods(typeof(QueryTools)), gatewayIdentity);

    private static IMcpServerBuilder RegisterMethods(IMcpServerBuilder mcp, Type toolType, IEnumerable<MethodInfo> methods,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity)
    {
        foreach (var method in methods)
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var tool = McpServerTool.Create(method,
                context => ActivatorUtilities.CreateInstance(context.Services!, toolType));
            if (attribute.Name == "nwd_health_check" && gatewayIdentity is not null)
            {
                var meta = tool.ProtocolTool.Meta ??= new System.Text.Json.Nodes.JsonObject();
                meta[HealthRuntimeInfo.ClientRuntimeMetadataKey] = System.Text.Json.Nodes.JsonNode.Parse(
                    HealthRuntimeInfo.ClientRuntime(gatewayIdentity).ToString());
            }
            if (AlwaysLoadToolNames.Contains(attribute.Name, StringComparer.Ordinal))
            {
                var meta = tool.ProtocolTool.Meta ??= new System.Text.Json.Nodes.JsonObject();
                meta[AlwaysLoadMetadataKey] = true;
                meta[AntigravityAlwaysLoadMetadataKey] = true;
            }
            mcp.WithTools(new[] { tool });
        }
        return mcp;
    }

    internal static IReadOnlyList<Type> ResolveToolTypesForRegistration(NwdMcpConfig config)
    {
        var ts = ToolsetFilter.Resolve(config);
        var types = new List<Type>();
        foreach (var registration in ToolsetRegistrations)
            if (ts.Contains(registration.Name))
                types.Add(registration.ToolType);
        return types;
    }
}
