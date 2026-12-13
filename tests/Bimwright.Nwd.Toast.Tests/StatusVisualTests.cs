using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Plugin;
using Bimwright.Nwd.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

internal static class StatusVisualTests
{
    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-toast-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        NwdToastStatusWindow window = null;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            PluginSettings.FilePathOverride = path;
            File.WriteAllText(path, "{ invalid JSON");
            NwdActivityToast.IdleSeconds = 20;
            window = new NwdToastStatusWindow();
            var idle = Field<ComboBox>(window, "_idle");
            var apply = Field<Button>(window, "_apply");
            idle.SelectedIndex = 2; // 30 seconds
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var root = (StackPanel)((ScrollViewer)window.Content).Content;
            var feedback = root.Children.OfType<TextBlock>().SingleOrDefault(text =>
                text.Visibility == Visibility.Visible && text.Text.Contains("could not be saved"));
            if (feedback == null)
                throw new Exception("Failed idle save must display an explanation in Settings.");
            if (NwdActivityToast.IdleSeconds != 20 || !apply.IsEnabled)
                throw new Exception("Failed save must keep the active duration and allow retry.");
            if (File.ReadAllText(path) != "{ invalid JSON")
                throw new Exception("Failed save overwrote the existing configuration.");
            File.WriteAllText(path, "{\"unrelated\":42}");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (NwdActivityToast.IdleSeconds != 30 || PluginSettings.LoadToastIdleSeconds() != 30 || apply.IsEnabled)
                throw new Exception("Retry must persist and apply the selected duration.");
            if (feedback.Visibility == Visibility.Visible && feedback.Text.Length != 0)
                throw new Exception("Successful retry must clear the previous save error.");
            if (!File.ReadAllText(path).Contains("unrelated"))
                throw new Exception("Saving idle duration removed another preference.");
        }
        finally
        {
            if (window != null)
            {
                // Avoid a discard confirmation when a failing assertion leaves a staged value.
                Field<ComboBox>(window, "_idle").SelectedIndex =
                    Array.IndexOf(PluginSettings.ToastIdleChoices, Field<int>(window, "_savedIdle"));
                window.Close();
            }
            PluginSettings.FilePathOverride = previousPath;
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS: Settings shows failed idle save, preserves active duration and retries successfully");
    }

    // FC-TST-04
    internal static void RunPause()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-toast-snooze-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        NwdToastStatusWindow window = null;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            PluginSettings.FilePathOverride = path;
            File.WriteAllText(path, "{\"unrelated\":true}");
            NwdActivityToast.ToastEnabled = true;
            window = new NwdToastStatusWindow();
            var enabled = Field<CheckBox>(window, "_toastEnabled");
            var paused = Field<CheckBox>(window, "_paused");
            if (!paused.IsEnabled || paused.IsChecked == true || ToastSnooze.IsActive())
                throw new Exception("Pause for today must start enabled and unchecked.");

            paused.IsChecked = true;
            var saved = JObject.Parse(File.ReadAllText(path));
            if (!ToastSnooze.IsActive() || string.IsNullOrWhiteSpace(saved.Value<string>("toastSnoozedDate"))
                || !saved.Value<bool>("unrelated"))
                throw new Exception("Pause for today must save at once and keep the other preferences.");

            paused.IsChecked = false;
            if (ToastSnooze.IsActive() || JObject.Parse(File.ReadAllText(path))["toastSnoozedDate"] != null)
                throw new Exception("Unchecking Pause for today must remove toastSnoozedDate at once.");

            if (!ToastSnooze.PauseForToday())
                throw new Exception("A pause from the card could not be saved.");
            if (paused.IsChecked != true)
                throw new Exception("An open Status window must follow a pause made on the card.");

            enabled.IsChecked = false;
            if (paused.IsEnabled)
                throw new Exception("Turning toasts off must disable Pause for today.");
            enabled.IsChecked = true;
            if (!paused.IsEnabled || paused.IsChecked == true || ToastSnooze.IsActive())
                throw new Exception("Turning toasts back on must end the pause and re-enable the switch.");

            File.WriteAllText(path, "{ invalid JSON");
            paused.IsChecked = true;
            var error = Field<TextBlock>(window, "_pausedError");
            if (error.Visibility != Visibility.Visible || paused.IsChecked == true || File.ReadAllText(path) != "{ invalid JSON")
                throw new Exception("A failed save must show the error, keep the switch off and leave the file alone.");
        }
        finally
        {
            window?.Close();
            PluginSettings.FilePathOverride = previousPath;
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS: Status Pause for today saves at once, follows the card and ends when toasts turn on");
    }

    /// <summary>
    /// Q11-Toast: Appearance (Light/Dark) saves at once and previews live; Glass opacity runs 70-100 % in 2 % steps from
    /// 80 %, previews while the slider moves and saves on release. A legacy "auto" reads as Light, other preferences
    /// stay, and a failed save shows the error without touching the file.
    /// </summary>
    internal static void RunAppearance()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-toast-appearance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        NwdToastStatusWindow window = null;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            PluginSettings.FilePathOverride = path;
            File.WriteAllText(path, "{\"unrelated\":7,\"toastTheme\":\"auto\"}");
            // The plug-in loads both preferences like this when it starts.
            NwdActivityToast.ToastTheme = PluginSettings.LoadToastTheme();
            NwdActivityToast.GlassOpacity = PluginSettings.LoadToastOpacity();
            window = new NwdToastStatusWindow();
            var theme = Field<ComboBox>(window, "_theme");
            var opacity = Field<Slider>(window, "_opacity");
            var value = Field<TextBlock>(window, "_opacityValue");
            var error = Field<TextBlock>(window, "_appearanceError");
            if (theme.SelectedIndex != 0 || opacity.Value != 80 || value.Text != "80%" || opacity.Minimum != 70
                || opacity.Maximum != 100 || opacity.TickFrequency != 2 || !opacity.IsSnapToTickEnabled
                || error.Visibility == Visibility.Visible)
                throw new Exception("A legacy auto theme must read as Light, and Glass opacity must start at 80 % on a 70-100 % slider in 2 % steps.");

            theme.SelectedIndex = 1;
            var saved = JObject.Parse(File.ReadAllText(path));
            if (saved.Value<string>("toastTheme") != "dark" || saved.Value<int>("unrelated") != 7
                || NwdActivityToast.ToastTheme != "dark")
                throw new Exception("Dark must save at once, preview live and keep the other preferences.");

            opacity.Value = 90;
            if (NwdActivityToast.GlassOpacity != 90 || value.Text != "90%"
                || JObject.Parse(File.ReadAllText(path))["toastOpacity"] != null)
                throw new Exception("Moving the opacity slider must preview live without saving.");
            opacity.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            if (PluginSettings.LoadToastOpacity() != 90 || JObject.Parse(File.ReadAllText(path)).Value<int>("unrelated") != 7)
                throw new Exception("Releasing the opacity thumb must save the value and keep the other preferences.");

            opacity.Value = 75;                                              // between steps: the 2 % step wins
            if (NwdActivityToast.GlassOpacity != 76 || value.Text != "76%")
                throw new Exception("Glass opacity must snap to the 2 % step: " + value.Text);
            opacity.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            if (PluginSettings.LoadToastOpacity() != 76)
                throw new Exception("A click on the opacity track must save the value on release.");

            File.WriteAllText(path, "{ invalid JSON");
            theme.SelectedIndex = 0;
            if (error.Visibility != Visibility.Visible || File.ReadAllText(path) != "{ invalid JSON")
                throw new Exception("A failed theme save must show the error and leave the file alone.");
            File.WriteAllText(path, "{\"unrelated\":7}");
            opacity.Value = 84;
            opacity.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            if (error.Visibility == Visibility.Visible || PluginSettings.LoadToastOpacity() != 84)
                throw new Exception("A later successful save must clear the error.");
        }
        finally
        {
            window?.Close();
            PluginSettings.FilePathOverride = previousPath;
            NwdActivityToast.ToastTheme = PreferenceValues.DefaultToastTheme;
            NwdActivityToast.GlassOpacity = PreferenceValues.DefaultToastOpacityPercent;
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS: Status Appearance saves Light/Dark at once; Glass opacity previews live, snaps to 2 % and saves on release");
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
}

namespace Bimwright.Nwd.Shared.Plugin
{
    // Host boundary for the real Settings window. Config I/O and UI handlers remain production code;
    // only the Navisworks session adapter is replaced so this harness needs no Autodesk installation.
    internal static class NwdActivityToast
    {
        internal static int IdleSeconds = 20;
        internal static bool ToastEnabled = true;
        internal static bool Enabled => ToastEnabled;
        internal static bool Paused => ToastSnooze.IsActive();
        internal static bool SetPaused(bool paused) => paused ? ToastSnooze.PauseForToday() : ToastSnooze.Resume();
        internal static bool ShowBranding => false;
        internal static bool RecordCalls => false;
        internal static ToastPositionOptions PositionOptions => new ToastPositionOptions();
        internal static bool ApplyPosition(ToastPositionOptions options) => true;
        internal static void ApplyEnabled(bool value)
        {
            ToastEnabled = value;
            if (value) ToastSnooze.ResumeIfPaused();
        }
        internal static void ApplyBranding(bool value) { }
        internal static void ApplyRecord(bool value) { }
        internal static void ShowHistoryWindow() { }
        internal static int ReportsOpened;
        internal static void ShowReportsWindow(string reportId = null) => ReportsOpened++;
        internal static int GlassOpacity = PreferenceValues.DefaultToastOpacityPercent;
        internal static void SetGlassOpacity(int percent) => GlassOpacity = percent;
        internal static string ToastTheme = PreferenceValues.DefaultToastTheme;
        internal static void SetToastTheme(string theme) => ToastTheme = PreferenceValues.ToastTheme(theme);
        internal static void SetIdleSeconds(int seconds) => IdleSeconds = seconds;
    }
}

namespace Bimwright.Nwd.Shared.Update
{
    // Host boundary stub for McpToastHost.ShowHistory: visual tests never probe GitHub.
    internal static class UpdateNoticeCoordinator
    {
        internal static void TriggerFromUi() { }
    }
}
