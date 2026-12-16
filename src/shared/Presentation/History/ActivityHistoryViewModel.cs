#nullable enable
using System;
using System.Collections.ObjectModel;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Views.Toast;

namespace Bimwright.Nwd.Shared.Presentation.History
{
    public sealed class ActivityHistoryViewModel : StatusViewModel
    {
        private readonly IHistoryRuntime _runtime;
        private readonly IHistoryDialogs _dialogs;
        private McpCallEntry? _selectedEntry;
        private string _search = string.Empty;
        private string _filter = "all";
        private string _kind = "all";
        private bool _showServerDescription;
        private bool _suppressTransientSelectionClear;
        private bool _disposed;

        public ActivityHistoryViewModel(IHistoryRuntime runtime, IHistoryDialogs dialogs)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            NewSessionCommand = new RelayCommand(NewSession, () => !_disposed);
            OpenLogsCommand = new RelayCommand(_runtime.OpenLogs, () => !_disposed);
        }

        public ObservableCollection<McpCallEntry> Entries => _runtime.Entries;
        public RelayCommand NewSessionCommand { get; }
        public RelayCommand OpenLogsCommand { get; }

        public string SearchText
        {
            get => _search;
            set => SetProperty(ref _search, value ?? string.Empty);
        }

        public string ResultFilter
        {
            get => _filter;
            set
            {
                if (value != null)
                    SetProperty(ref _filter, value);
            }
        }

        public string KindFilter
        {
            get => _kind;
            set
            {
                if (value != null)
                    SetProperty(ref _kind, value);
            }
        }

        public bool ShowServerDescription
        {
            get => _showServerDescription;
            set => SetProperty(ref _showServerDescription, value);
        }

        public McpCallEntry? SelectedEntry
        {
            get => _selectedEntry;
            set
            {
                if (_suppressTransientSelectionClear && value == null) return;
                if (!SetProperty(ref _selectedEntry, value)) return;
                UpdateSelectionStatus();
            }
        }

        internal void RunPreservingSelection(Action action)
        {
            var previous = _suppressTransientSelectionClear;
            _suppressTransientSelectionClear = true;
            try { action(); }
            finally { _suppressTransientSelectionClear = previous; }
        }

        public string? Description(string? toolName) => _runtime.Description(toolName);

        public string? ParametersSchema(string? toolName) => _runtime.ParametersSchema(toolName);

        public string? ServerDescription(McpCallEntry? entry)
        {
            if (entry == null) return null;
            if (!string.IsNullOrWhiteSpace(entry.ServerDescription))
                return entry.ServerDescription;
            return _runtime.ServerDescription(entry.ToolName);
        }

        public bool Matches(McpCallEntry? entry)
        {
            if (entry == null) return false;
            if (SearchText.Length > 0
                && !Contains(entry.ToolName, SearchText)
                && !Contains(entry.Summary, SearchText)
                && !Contains(entry.ParamsJson, SearchText)
                && !Contains(entry.ErrorMessage, SearchText))
            {
                return false;
            }
            if ((ResultFilter == "success" && !entry.Success) || (ResultFilter == "failed" && entry.Success))
                return false;
            var kind = ToolActivityClassifier.Classify(entry);
            return !((KindFilter == "read" && kind != ToolActivityKind.Read)
                || (KindFilter == "write" && kind != ToolActivityKind.Write));
        }

        private static bool Contains(string? value, string term) =>
            value != null && value.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;

        private void NewSession()
        {
            if (!_dialogs.ConfirmNewSession()) return;
            _runtime.ClearSession();
            SelectedEntry = null;
            SetStatus(string.Empty);
            OnPropertyChanged(nameof(SelectedEntry));
        }

        private void UpdateSelectionStatus()
        {
            var entry = SelectedEntry;
            if (entry == null)
            {
                SetStatus(string.Empty);
                return;
            }
            SetStatus(
                $"{entry.DurationMs}ms · {(entry.Success ? L.T("history.footer.ok") : L.T("history.footer.fail"))} · {entry.TimeLabel}",
                entry.Success ? UiTone.Neutral : UiTone.Error);
        }

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _runtime.Dispose();
            NewSessionCommand.RaiseCanExecuteChanged();
            OpenLogsCommand.RaiseCanExecuteChanged();
        }
    }
}
