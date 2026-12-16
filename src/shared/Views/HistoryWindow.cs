#nullable disable
using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Presentation.History;

namespace Bimwright.Nwd.Shared.Views
{
    public sealed class HistoryWindow : Window, IDisposable
    {
        private readonly ActivityHistoryViewModel _vm;
        private readonly ActivityHistoryView _activitiesView;
        private readonly TextBlock _shellStatus;
        private readonly Button _closeButton;
        private readonly string _identity;
        private bool _shutdown;
        private bool _disposed;

        public HistoryWindow(McpSessionLog log, string identity = null)
            : this(new Infrastructure.UI.HistoryRuntime(log), null, identity)
        {
        }

        public HistoryWindow(IHistoryRuntime runtime, IHistoryDialogs dialogs = null, string identity = null)
        {
            _identity = identity;
            _vm = new ActivityHistoryViewModel(runtime, dialogs ?? new Infrastructure.UI.HistoryDialogs(this));
            DataContext = _vm;

            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(960, area.Width);
            MinHeight = Math.Min(640, area.Height);
            MaxWidth = Math.Max(MinWidth, Math.Min(1400, area.Width));
            MaxHeight = Math.Max(MinHeight, Math.Min(900, area.Height));
            Width = Math.Min(Math.Max(1100, MinWidth), MaxWidth);
            Height = Math.Min(Math.Max(720, MinHeight), MaxHeight);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            Resources.MergedDictionaries.Add(BimwrightStyles.Dictionary);
            ScrollBarFadeBehavior.SetIsEnabled(this, true);

            _activitiesView = new ActivityHistoryView(_vm);

            _shellStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _shellStatus.SetBinding(TextBlock.TextProperty, new Binding(nameof(ActivityHistoryViewModel.StatusText)) { Source = _vm });
            _shellStatus.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(ActivityHistoryViewModel.StatusTone)) { Source = _vm, Converter = new ToneConverter() });

            _closeButton = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            _closeButton.Click += (s, e) => Close();

            var closePanel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_closeButton, Dock.Right);
            closePanel.Children.Add(_closeButton);
            closePanel.Children.Add(_shellStatus);

            var closeBar = new Border
            {
                Background = FrozenBrush(0xF7, 0xF8, 0xFA),
                BorderBrush = FrozenBrush(0xE0, 0xE0, 0xE0),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 8),
                Child = closePanel
            };

            var shell = new Grid();
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shell.Children.Add(_activitiesView);
            Grid.SetRow(closeBar, 1);
            shell.Children.Add(closeBar);
            Content = shell;

            _vm.PropertyChanged += OnViewModelChanged;
            Closed += (s, e) => Dispose();
            ApplyLocalization();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed || e.PropertyName != nameof(ActivityHistoryViewModel.StatusText)) return;
            if (string.IsNullOrEmpty(_vm.StatusText))
                _shellStatus.ToolTip = null;
            else
                HistoryChrome.Guide(_shellStatus, _vm.StatusText);
        }

        private void ApplyLocalization()
        {
            var brand = string.IsNullOrWhiteSpace(_identity) ? BrandAssets.Wordmark : _identity;
            Title = L.T("history.window.title", ("brand", brand));
            _closeButton.Content = L.T("update.close");
        }

        public void CloseForShutdown()
        {
            _shutdown = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_shutdown)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _vm.PropertyChanged -= OnViewModelChanged;
            _activitiesView.Dispose();
            BindingOperations.ClearAllBindings(_shellStatus);
            DataContext = null;
            _vm.Dispose();
        }

        private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private sealed class ToneConverter : IValueConverter
        {
            public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
                Equals(value, UiTone.Error) ? Brushes.Firebrick :
                Equals(value, UiTone.Review) ? FrozenBrush(0x9A, 0x34, 0x12) :
                Brushes.DimGray;

            public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
        }
    }
}
