#nullable enable
using System;
using System.Windows;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Presentation.History;

namespace Bimwright.Nwd.Shared.Infrastructure.UI
{
    public sealed class HistoryDialogs : IHistoryDialogs
    {
        private readonly Window _owner;

        public HistoryDialogs(Window owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        public bool ConfirmNewSession() =>
            MessageBox.Show(
                _owner,
                L.T("history.newSession.confirm"),
                L.T("history.newSession.title"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question) == MessageBoxResult.OK;
    }
}
