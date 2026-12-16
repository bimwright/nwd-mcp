#nullable enable
using System;
using System.Collections.Generic;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Logging;

namespace Bimwright.Nwd.Shared.Views.Toast
{
    public enum ToolActivityKind
    {
        Read,
        Write
    }

    public static class ToolActivityClassifier
    {
        private static readonly HashSet<string> ExactWriteCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "open_file",
            "import_model",
            "save_viewpoint",
            "hide_items",
            "unhide_all",
            "send_code",
            "run_baked_tool",
            "apply_bake",
            "switch_target",
            "save_code_module",
            "delete_code_module",
            "save_skill",
            "delete_skill",
            "accept_bake_suggestion",
            "dismiss_bake_suggestion"
        };

        private static readonly string[] WritePrefixes =
        {
            "create_",
            "delete_",
            "set_",
            "add_",
            "update_",
            "change_",
            "apply_",
            "save_",
            "hide_",
            "unhide_",
            "open_",
            "import_",
            "export_",
            "remove_",
            "rename_",
            "replace_",
            "accept_",
            "dismiss_"
        };

        public static ToolActivityKind Classify(McpCallEntry? entry)
        {
            if (entry?.IsReadOnly != null)
                return entry.IsReadOnly.Value ? ToolActivityKind.Read : ToolActivityKind.Write;
            return Classify(entry?.ToolName);
        }

        public static ToolActivityKind Classify(string? commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
                return ToolActivityKind.Read;

            var trimmed = commandName!.Trim();
            var normalized = trimmed.StartsWith("nwd_", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(4)
                : trimmed;

            if (NwdCommandCatalog.TryGet(normalized, out var info))
                return info.IsReadOnly ? ToolActivityKind.Read : ToolActivityKind.Write;

            if (ExactWriteCommands.Contains(normalized))
                return ToolActivityKind.Write;

            foreach (var prefix in WritePrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return ToolActivityKind.Write;
            }

            return ToolActivityKind.Read;
        }
    }
}
