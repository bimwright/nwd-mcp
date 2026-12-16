#nullable enable
using System;
using System.ComponentModel;
using Bimwright.Nwd.Shared.Views.Toast;

namespace Bimwright.Nwd.Shared.Presentation.History
{
    public enum UiTone { Neutral, Error, Review }

    public interface IHistoryTabState : INotifyPropertyChanged, IDisposable
    {
        string StatusText { get; }
        UiTone StatusTone { get; }
    }

    public abstract class StatusViewModel : ObservableObject, IHistoryTabState
    {
        private string _statusText = string.Empty;
        private UiTone _statusTone;

        public string StatusText => _statusText;
        public UiTone StatusTone => _statusTone;

        protected void SetStatus(string? text, UiTone tone = UiTone.Neutral)
        {
            SetProperty(ref _statusTone, tone, nameof(StatusTone));
            SetProperty(ref _statusText, text ?? string.Empty, nameof(StatusText));
        }

        public abstract void Dispose();
    }
}
