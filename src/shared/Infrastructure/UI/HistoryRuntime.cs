#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Presentation.History;
using Bimwright.Nwd.Shared.ToolCatalog;

namespace Bimwright.Nwd.Shared.Infrastructure.UI
{
    public sealed class HistoryRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;

        public HistoryRuntime(McpSessionLog log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public ObservableCollection<McpCallEntry> Entries => _log.Entries;

        public void ClearSession() => _log.Clear();

        public string? Description(string? toolName)
        {
            var entry = ToolCatalogStore.FindTool(toolName);
            return entry?.Description;
        }

        public string? ServerDescription(string? toolName)
        {
            var entry = ToolCatalogStore.FindTool(toolName);
            return entry?.FullDescriptionEn ?? entry?.Description;
        }

        public string? ParametersSchema(string? toolName) =>
            ToolCatalogStore.FindTool(toolName)?.ParametersSchema;

        public void OpenLogs()
        {
            var folder = NwdCallLog.DirectoryPath;
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        public void Dispose()
        {
        }
    }
}
