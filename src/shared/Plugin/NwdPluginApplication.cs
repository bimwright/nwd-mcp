using System;
using System.IO;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Transport;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Update;
using NW = Autodesk.Navisworks.Api;
using NWP = Autodesk.Navisworks.Api.Plugins;

namespace Bimwright.Nwd.Shared.Plugin;

[NWP.Plugin("Bimwright.Nwd.Plugin", "BMWR", DisplayName = "Bimwright Navisworks MCP", ToolTip = "Bimwright MCP gateway for Autodesk Navisworks Manage")]
public sealed class NwdPluginApplication : NWP.EventWatcherPlugin
{
    private static TcpTransportServer? _server;
    private static bool _idleHooked;

    public override void OnLoaded()
    {
        if (_server != null) return;
        PluginAssemblyResolver.Register();
        NavisworksUiThreadInvoker.Capture();
        // Manage-only product: ApplicationPlugins RuntimeRequirements already
        // gates Platform=NAVMAN. HostProduct was removed from the public API in
        // recent Navisworks releases, so do not probe it here.

        var year = 2026;
#if NAVIS2022
        year = 2022;
#elif NAVIS2023
        year = 2023;
#elif NAVIS2024
        year = 2024;
#elif NAVIS2025
        year = 2025;
#elif NAVIS2026
        year = 2026;
#elif NAVIS2027
        year = 2027;
#endif

        var readOnly = PluginEnvBool("BIMWRIGHT_NWD_PLUGIN_READ_ONLY", defaultValue: false);
        var enableSendCode = PluginEnvBool("BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE", defaultValue: true);
        var enableToolBaker = PluginEnvBool("BIMWRIGHT_NWD_PLUGIN_ENABLE_TOOLBAKER", defaultValue: true);
        var enableAdaptiveBake = PluginEnvBool("BIMWRIGHT_NWD_PLUGIN_ENABLE_ADAPTIVE_BAKE", defaultValue: true);

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var descriptorDir = Path.Combine(appData, "Bimwright", "nwd-mcp");

        var options = new PluginOptions(year, enableSendCode, 0, readOnly, enableToolBaker, enableAdaptiveBake);
        var server = new TcpTransportServer(options, descriptorDir) { ReadDocument = NavisworksDocumentIdentity.Read };
        NwdCallLog.SetEnabled(PluginSettings.LoadRecordCalls());
        NwdCallLog.Maintain();
        try
        {
            NwdActivityToast.Attach(server, options, descriptorDir);
            server.Start(NwdCommandRegistry.Build(options));
            _server = server;
        }
        catch
        {
            server.Dispose();
            NwdActivityToast.Stop();
            throw;
        }

        if (!_idleHooked)
        {
            NW.Application.Idle += OnIdleToast;
            NW.Application.GuiCreated += OnGuiCreated;
            _idleHooked = true;
        }
        NavisworksDocumentIdentity.Attach();
        UpdateNoticeCoordinator.Start(descriptorDir, typeof(NwdPluginApplication).Assembly);
    }

    public override void OnUnloading()
    {
        UpdateNoticeCoordinator.Stop();
        if (_idleHooked)
        {
            NW.Application.Idle -= OnIdleToast;
            NW.Application.GuiCreated -= OnGuiCreated;
            _idleHooked = false;
        }
        NavisworksDocumentIdentity.Detach();
        NwdActivityToast.Stop();
        _server?.Dispose();
        _server = null;
    }

    /// <summary>
    /// Reads an optional host-side boolean environment switch. Unset/blank keeps <paramref name="defaultValue"/>;
    /// 1/true/yes/on means true and any other non-empty value means false.
    /// </summary>
    private static bool PluginEnvBool(string name, bool defaultValue)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (raw is null || raw.Trim().Length == 0)
            return defaultValue;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "1":
            case "true":
            case "yes":
            case "on":
                return true;
            default:
                return false;
        }
    }

    private static void OnIdleToast(object sender, EventArgs e)
    {
        NavisworksUiThreadInvoker.Capture();
        CaptureMainWindow();
        _server?.RefreshDocumentInfo();
        NwdActivityToast.OnIdle();
    }

    /// <summary>The main frame HWND for the modal-dialog probe (FC-BUSY-01). UI thread only.</summary>
    private static void CaptureMainWindow()
    {
        if (ModalDialogProbe.MainWindow != IntPtr.Zero) return;
        try { ModalDialogProbe.MainWindow = NW.Application.Gui?.MainWindow?.Handle ?? IntPtr.Zero; }
        catch { /* advisory */ }
    }

    private static void OnGuiCreated(object sender, EventArgs e)
    {
        NavisworksUiThreadInvoker.Capture();
        CaptureMainWindow();
        NwdActivityToast.OnIdle();
    }
}
