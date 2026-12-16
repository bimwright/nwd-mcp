#nullable enable
using System;
using System.Collections.ObjectModel;
using Bimwright.Nwd.Shared.Logging;

namespace Bimwright.Nwd.Shared.Presentation.History
{
    public interface IHistoryRuntime : IDisposable
    {
        ObservableCollection<McpCallEntry> Entries { get; }
        void ClearSession();
        string? Description(string? toolName);
        string? ServerDescription(string? toolName);
        string? ParametersSchema(string? toolName);
        void OpenLogs();
    }

    public interface IHistoryDialogs
    {
        bool ConfirmNewSession();
    }
}
