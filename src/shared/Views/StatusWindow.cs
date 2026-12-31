using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Presentation.Status;
using Bimwright.Nwd.Shared.Views.Toast;

namespace Bimwright.Nwd.Shared.Views;

/// <summary>
/// The ribbon's Status window: connection, History and Reports, safety switches, toast settings and version, laid out
/// like rvt-mcp's Settings window. Modeless, on Navisworks' UI thread. Every choice applies and saves at once; the
/// opacity previews while the slider moves and is saved on release. A one-second timer shows what the ribbon, the
/// toast or a client changes meanwhile.
/// </summary>
internal sealed class StatusWindow : Window
{
    private const string Repository = "https://github.com/bimwright/nwd-mcp";
    private const string SaveFailed = "toast.status.saveFailed";
    private const string NotSaved = "settings.notSaved";

    private readonly IStatusRuntime _runtime;
    private readonly DispatcherTimer _refresh;
    private readonly List<DispatcherTimer> _copied = new();

    // While true the controls are being filled from a snapshot: their events are not the user's.
    private bool _reading;
    private bool _opacityMoved;
    private StatusSnapshot _state;

    private readonly TabItem _toast;
    private readonly Border _statePill = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 4) };
    private readonly Ellipse _stateDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stateText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _target = LabelText();
    private readonly TextBlock _transport = LabelText();
    private readonly TextBlock _lastCall = ValueText();
    private readonly TextBlock _sendCode = ValueText();
    private readonly TextBlock _readOnly = ValueText();
    private readonly TextBlock _configPath = CaptionText();
    private readonly TextBlock _toastEnvironment = CaptionText(L.T("status.envOverride", ("name", PluginSettings.EnvEnableToast)));
    private readonly TextBlock _opacityValue = new()
    {
        Width = 38, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0), FontSize = 12, Foreground = StatusStyles.Secondary,
    };
    private readonly Button _history = new() { MinWidth = 72, Content = L.T("status.open") };
    private readonly Button _reports = new() { MinWidth = 72, Content = L.T("status.open") };
    private readonly CheckBox _toastsOn = new();
    private readonly CheckBox _paused = new();
    private readonly CheckBox _branding = new();
    private readonly ComboBox _theme = Choice(140, "settings.toast.theme.light", "settings.toast.theme.dark");
    private readonly Slider _opacity = new()
    {
        Minimum = PreferenceValues.MinToastOpacityPercent, Maximum = PreferenceValues.MaxToastOpacityPercent,
        TickFrequency = PreferenceValues.ToastOpacityStepPercent, SmallChange = PreferenceValues.ToastOpacityStepPercent,
        LargeChange = 10, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 140,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly ComboBox _horizontal = Choice(120, "settings.toast.left", "settings.toast.right");
    private readonly ComboBox _vertical = Choice(120, "settings.toast.top", "settings.toast.bottom");
    private readonly CheckBox _drag = new();
    private readonly Button _resetPosition = new() { MinWidth = 88, Content = L.T("settings.toast.reset.button") };
    private readonly ComboBox _idle = new() { Width = 120, ItemStringFormat = "{0} s" };

    public StatusWindow(IStatusRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _state = runtime.Read();

        var area = SystemParameters.WorkArea;
        Title = BrandAssets.ProductName + " · " + L.T("ribbon.settings.text");
        Width = Math.Min(660, area.Width);
        Height = Math.Min(640, area.Height);
        MinWidth = Math.Min(594, Width);
        MinHeight = Math.Min(480, Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Foreground = StatusStyles.Text;
        Background = StatusStyles.Background;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Resources.MergedDictionaries.Add(StatusStyles.Create());
        ScrollBarFadeBehavior.SetIsEnabled(this, true);

        _toast = Tab("settings.tab.toast", BuildToast());
        var tabs = new TabControl { Margin = new Thickness(20, 6, 20, 0) };
        tabs.Items.Add(Tab("settings.tab.general", BuildGeneral()));
        tabs.Items.Add(_toast);
        tabs.Items.Add(Tab("settings.tab.about", BuildAbout()));
        var root = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(tabs);
        Content = root;

        Refresh();
        Connect();

        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += (_, _) => Refresh();
        Loaded += (_, _) => _refresh.Start();
        ToastSnooze.Changed += OnPauseChanged;
        // Not the preview event: Escape first closes an open drop-down.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Closing += (_, _) => CommitOpacity();
        Closed += (_, _) =>
        {
            _refresh.Stop();
            foreach (var timer in _copied) timer.Stop();
            ToastSnooze.Changed -= OnPauseChanged;
        };
    }

    /// <summary>Opens on the toast settings, as the gear of the toast card asks.</summary>
    public void ShowToastTab() => _toast.IsSelected = true;

    /// <summary>The card was dragged while the window is open: show its place and whether it was saved.</summary>
    public void OnCardMoved(bool saved)
    {
        if (saved) ClearPositionErrors();
        else ShowError(_drag, SaveFailed);
        Refresh();
    }

    // ── State ─────────────────────────────────────────────────────────

    /// <summary>Raised on the thread that made the change: the card's, or this one.</summary>
    private void OnPauseChanged()
    {
        if (Dispatcher.CheckAccess()) Refresh();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(Refresh));
    }

    internal void Refresh()
    {
        try { _state = _runtime.Read(); } catch { return; }
        _reading = true;
        try
        {
            var (fill, dot, text) = _state.ListenerRunning
                ? (StatusStyles.SuccessFill, StatusStyles.SuccessDot, StatusStyles.SuccessText)
                : (StatusStyles.WarningFill, StatusStyles.WarningDot, StatusStyles.WarningText);
            _statePill.Background = fill;
            _stateDot.Fill = dot;
            _stateText.Foreground = text;
            _stateText.Text = StatusText.State(_state);
            _lastCall.Text = StatusText.LastCall(_state, DateTime.Now);
            Facts(_target, (L.T("status.target"), _state.TargetId));
            Facts(_transport, (L.T("status.transport"), "TCP"), (L.T("status.transport.port"), _state.Port.ToString()));
            _sendCode.Text = StatusText.OnOff(_state.SendCodeEnabled);
            _readOnly.Text = StatusText.OnOff(_state.ReadOnly);
            _configPath.Text = _state.ConfigPath;

            _toastsOn.IsChecked = _state.ToastsOn;
            _toastEnvironment.Visibility = _state.ToastsSetByEnvironment ? Visibility.Visible : Visibility.Collapsed;
            _paused.IsChecked = _state.Paused;
            _branding.IsChecked = _state.ShowBranding;
            _paused.IsEnabled = _branding.IsEnabled = _state.ToastsOn;
            _theme.SelectedIndex = PreferenceValues.ResolveToastDark(_state.Theme) ? 1 : 0;
            if (!_opacityMoved) _opacity.Value = _state.Opacity;
            _opacityValue.Text = GlassOpacity() + "%";
            _horizontal.SelectedIndex = _state.Position.Right ? 1 : 0;
            _vertical.SelectedIndex = _state.Position.Bottom ? 1 : 0;
            _drag.IsChecked = _state.Position.DragEnabled;
            _resetPosition.IsEnabled = _state.Position.HasOffset;
            _idle.SelectedItem = PluginSettings.NormalizeToastIdleSeconds(_state.IdleSeconds);
        }
        finally { _reading = false; }
    }

    // ── Choices ───────────────────────────────────────────────────────

    private void Connect()
    {
        _history.Click += (_, _) => _runtime.ShowHistory();
        _reports.Click += (_, _) => _runtime.ShowReports();
        OnSwitch(_toastsOn, SaveFailed, _runtime.SetToastsOn);
        OnSwitch(_paused, NotSaved, _runtime.SetPaused);
        OnSwitch(_branding, SaveFailed, _runtime.SetBranding);
        OnSwitch(_drag, SaveFailed, on => SavePosition(Position().WithDrag(on)));
        OnChoice(_theme, SaveFailed, () => _runtime.SetTheme(
            _theme.SelectedIndex == 1 ? PreferenceValues.ToastThemeDark : PreferenceValues.ToastThemeLight));
        OnChoice(_horizontal, SaveFailed, SaveCorner);
        OnChoice(_vertical, SaveFailed, SaveCorner);
        OnChoice(_idle, NotSaved, () => _runtime.SetIdleSeconds((int)_idle.SelectedItem));
        _resetPosition.Click += (_, _) => Apply(_resetPosition, SaveFailed, () => SavePosition(Position().WithOffset(null, null)));

        _opacity.ValueChanged += (_, _) =>
        {
            if (_reading) return;
            _opacityMoved = true;
            _opacityValue.Text = GlassOpacity() + "%";
            try { _runtime.PreviewOpacity(GlassOpacity()); } catch { }
        };
        _opacity.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => CommitOpacity()));
        _opacity.PreviewMouseLeftButtonUp += (_, _) => CommitOpacity();
        _opacity.KeyUp += (_, _) => CommitOpacity();
        _opacity.LostKeyboardFocus += (_, _) => CommitOpacity();
    }

    /// <summary>The card can be dragged while the window is open, so a change starts from the position of this moment.</summary>
    private ToastPositionOptions Position() => _runtime.Read().Position;

    private bool SaveCorner() =>
        SavePosition(Position().WithCorner(_horizontal.SelectedIndex == 1, _vertical.SelectedIndex == 1));

    /// <summary>The position is saved as a whole, so one success also settles an earlier failure on another row.</summary>
    private bool SavePosition(ToastPositionOptions position)
    {
        if (!_runtime.SetPosition(position)) return false;
        ClearPositionErrors();
        return true;
    }

    private void ClearPositionErrors()
    {
        foreach (var control in new FrameworkElement[] { _horizontal, _vertical, _drag, _resetPosition }) ShowError(control, null);
    }

    /// <summary>On the 2 % step also when the value does not come from the mouse or the keyboard.</summary>
    private int GlassOpacity() => PreferenceValues.ToastOpacityPercent((int)Math.Round(_opacity.Value));

    private void CommitOpacity()
    {
        if (!_opacityMoved) return;
        _opacityMoved = false;
        Apply(_opacity, SaveFailed, () => _runtime.SaveOpacity(GlassOpacity()));
    }

    private void OnSwitch(CheckBox control, string failed, Func<bool, bool> save)
    {
        RoutedEventHandler changed = (_, _) => Apply(control, failed, () => save(control.IsChecked == true));
        control.Checked += changed;
        control.Unchecked += changed;
    }

    private void OnChoice(ComboBox control, string failed, Func<bool> save)
    {
        control.SelectionChanged += (_, _) => { if (control.SelectedIndex >= 0) Apply(control, failed, save); };
        // A closed drop-down that has the focus takes the wheel as a new choice. Here that would save a setting while
        // the user only scrolls the page, so the page gets the wheel instead.
        control.PreviewMouseWheel += (_, e) =>
        {
            if (control.IsDropDownOpen) return;
            e.Handled = true;
            (control.Parent as UIElement)?.RaiseEvent(
                new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = control });
        };
    }

    private void Apply(FrameworkElement control, string failed, Func<bool> save)
    {
        if (_reading) return;
        bool saved;
        try { saved = save(); } catch { saved = false; }
        ShowError(control, saved ? null : failed);
        Refresh();   // a choice that did not take effect goes back to the value in use
    }

    /// <summary>The error line of the control's row (<see cref="Setting"/> keeps it in the Tag); null hides it.</summary>
    private static void ShowError(FrameworkElement control, string? key)
    {
        var error = (TextBlock)control.Tag;
        error.Text = key == null ? "" : L.T(key);
        error.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Pages ─────────────────────────────────────────────────────────

    private static UIElement BuildHeader()
    {
        var header = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(20, 14, 20, 0) };
        header.Inlines.Add(new Run(BrandAssets.WordmarkLeft) { Foreground = StatusStyles.BrandBim });
        header.Inlines.Add(new Run(BrandAssets.WordmarkRight) { Foreground = StatusStyles.BrandWright });
        header.Inlines.Add(new Run("  |  ") { FontWeight = FontWeights.Normal, Foreground = StatusStyles.NeutralDot });
        header.Inlines.Add(new Run("NWD-MCP"));
        header.Inlines.Add(new Run(" " + L.T("ribbon.settings.text")) { FontWeight = FontWeights.Normal, Foreground = StatusStyles.Secondary });
        return header;
    }

    private UIElement BuildGeneral()
    {
        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        pill.Children.Add(_stateDot);
        pill.Children.Add(_stateText);
        _statePill.Child = pill;
        AutomationProperties.SetName(_history, L.T("status.open") + ": " + L.T("status.history"));
        AutomationProperties.SetName(_reports, L.T("status.open") + ": " + L.T("settings.reports"));

        return Page(
            Heading("status.connection"),
            Card(
                Row(Label("status.state"), null, _statePill),
                Row(Label("status.lastCall"), null, _lastCall),
                Row(_target, null, CopyButton(() => _state.TargetId, "status.target")),
                Row(_transport, null, null)),
            Heading("status.activity"),
            Card(
                Row(Label("status.history"), Caption("status.history.help"), _history),
                Row(Label("settings.reports"), Caption("status.reports.help"), _reports)),
            Heading("status.safety"),
            Card(
                Row(Label("status.sendCode"), Caption("status.sendCode.help"), _sendCode),
                Row(Label("status.readOnly"), Caption("status.readOnly.help"), _readOnly)),
            Heading("status.privacy"),
            Card(
                Row(Label("settings.toast.heading"), Caption("status.privacy.toasts"), null),
                Row(Label("status.callLog"), Caption("status.callLog.help"), null),
                Row(Label("status.configFile"), _configPath, CopyButton(() => _state.ConfigPath, "status.configFile"))));
    }

    private UIElement BuildToast()
    {
        foreach (var seconds in PluginSettings.ToastIdleChoices) _idle.Items.Add(seconds);
        Typography.SetNumeralAlignment(_opacityValue, FontNumeralAlignment.Tabular);
        var opacity = new StackPanel { Orientation = Orientation.Horizontal };
        opacity.Children.Add(_opacity);
        opacity.Children.Add(_opacityValue);

        return Page(
            Heading("settings.toast.heading"),
            Card(
                Setting("settings.toast.enabled", _toastEnvironment, _toastsOn),
                Setting("settings.toast.snooze", Caption("settings.toast.snooze.help"), _paused),
                Setting("settings.toast.brand", Caption("settings.toast.brand.help"), _branding),
                Setting("settings.toast.theme", Caption("settings.toast.theme.help"), _theme),
                Setting("settings.toast.opacity", Caption("settings.toast.opacity.help"), _opacity, opacity),
                Setting("settings.toast.horizontal", Caption("settings.toast.position.help"), _horizontal),
                Setting("settings.toast.vertical", null, _vertical),
                Setting("settings.toast.drag", Caption("settings.toast.drag.help"), _drag),
                Setting("settings.toast.reset", Caption("settings.toast.reset.help"), _resetPosition),
                Setting("settings.toast.idle", Caption("settings.toast.idle.help"), _idle)));
    }

    private UIElement BuildAbout()
    {
        var assembly = typeof(StatusWindow).Assembly;
        var version = StatusText.Version(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "");
        var versionLine = CaptionText(L.T("settings.about.version") + " " + version);
        versionLine.FontSize = 13;
        var description = Caption("settings.about.description");
        description.FontSize = 13;
        description.Margin = new Thickness(0, 6, 0, 12);

        var license = new StackPanel { Orientation = Orientation.Horizontal };
        license.Children.Add(ValueText("Apache-2.0"));
        license.Children.Add(Link("settings.about.viewLicense", Repository + "/blob/master/LICENSE"));
        var links = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        links.Children.Add(Link("settings.about.github", Repository));
        links.Children.Add(Link("settings.about.issues", Repository + "/issues"));

        return Page(
            new TextBlock { Text = BrandAssets.ProductName, FontSize = 20, FontWeight = FontWeights.SemiBold },
            versionLine,
            description,
            Card(
                Row(Label("settings.about.author"), null, ValueText("Khoa Le")),
                Row(Label("settings.about.license"), null, license),
                Row(Label("settings.about.copyright"), null, ValueText("Copyright 2026 Khoa Le"))),
            links);
    }

    // ── Layout ────────────────────────────────────────────────────────

    /// <summary>The page borrows the right gutter so the scrollbar never touches the cards.</summary>
    private static TabItem Tab(string key, UIElement page) => new()
    {
        Header = L.T(key),
        Content = new ScrollViewer
        {
            Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, -16, 0),
        },
    };

    private static StackPanel Page(params UIElement[] parts)
    {
        var page = new StackPanel { Margin = new Thickness(0, 0, 16, 4) };
        foreach (var part in parts) page.Children.Add(part);
        return page;
    }

    private static TextBlock LabelText(string text = "") => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static TextBlock CaptionText(string text = "") => new()
        { Text = text, FontSize = 12, Foreground = StatusStyles.Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

    private static TextBlock ValueText(string text = "") => new() { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Heading(string key) =>
        new() { Text = L.T(key), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };

    private static TextBlock Label(string key) => LabelText(L.T(key));

    private static TextBlock Caption(string key) => CaptionText(L.T(key));

    /// <summary>"Name: value   |   Name: value" with the values in bold.</summary>
    private static void Facts(TextBlock text, params (string Name, string Value)[] facts)
    {
        text.Inlines.Clear();
        foreach (var (name, value) in facts)
        {
            if (text.Inlines.Count > 0) text.Inlines.Add(new Run("   |   ") { Foreground = StatusStyles.NeutralDot });
            text.Inlines.Add(new Run(name + ": "));
            text.Inlines.Add(new Run(value) { FontWeight = FontWeights.SemiBold });
        }
    }

    /// <summary>Label and caption on the left, control on the right.</summary>
    private static Grid Row(TextBlock label, TextBlock? caption, FrameworkElement? control, TextBlock? error = null)
    {
        var row = new Grid { Margin = new Thickness(14, 7, 14, 7), MinHeight = 28 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(label);
        if (caption != null) text.Children.Add(caption);
        if (error != null) text.Children.Add(error);
        row.Children.Add(text);
        if (control == null) return row;
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    /// <summary>
    /// A row the user can change: its error shows below the caption, and the input takes the label as its accessible
    /// name. <paramref name="holder"/> is the element to place when the input sits inside another one.
    /// </summary>
    private static Grid Setting(string labelKey, TextBlock? caption, FrameworkElement input, FrameworkElement? holder = null)
    {
        var error = new TextBlock
        {
            FontSize = 12, Foreground = StatusStyles.Error, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed,
        };
        input.Tag = error;
        AutomationProperties.SetName(input, L.T(labelKey));
        return Row(Label(labelKey), caption, holder ?? input, error);
    }

    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
                stack.Children.Add(new Border { Height = 1, Background = StatusStyles.Line, Margin = new Thickness(14, 0, 14, 0) });
            stack.Children.Add(row);
        }
        return new Border
        {
            Background = StatusStyles.Surface, BorderBrush = StatusStyles.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 16), Child = stack,
        };
    }

    private static ComboBox Choice(double width, params string[] keys)
    {
        var choice = new ComboBox { Width = width };
        foreach (var key in keys) choice.Items.Add(new ComboBoxItem { Content = L.T(key) });
        return choice;
    }

    private Button CopyButton(Func<string> value, string nameKey)
    {
        var button = new Button { MinWidth = 72, Content = L.T("failure.copy") };
        AutomationProperties.SetName(button, L.T("failure.copy") + ": " + L.T(nameKey));
        var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        back.Tick += (_, _) => { back.Stop(); button.Content = L.T("failure.copy"); };
        _copied.Add(back);
        button.Click += (_, _) =>
        {
            try { Clipboard.SetText(value()); } catch { return; }   // another program can hold the clipboard
            button.Content = L.T("settings.footer.copied");
            back.Stop();
            back.Start();
        };
        return button;
    }

    private Button Link(string key, string url)
    {
        var link = new Button { Style = (Style)FindResource("Link"), Margin = new Thickness(12, 0, 0, 0), Content = L.T(key) + " ↗" };
        link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } };
        return link;
    }
}
