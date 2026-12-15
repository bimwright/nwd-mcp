using System;
using System.IO;
using System.Linq;
using Bimwright.Nwd.Server;

internal static partial class Program
{
    /// <summary>Exit code when the configuration or the initial target selector is invalid.</summary>
    internal const int InvalidStartupExitCode = 2;

    /// <summary>
    /// Reads the configuration and creates the plug-in client. Returns null on success; on an invalid
    /// configuration writes one line to <paramref name="err"/> (stderr: stdout is the MCP transport) and
    /// returns the exit code, instead of ending the process with an unhandled exception and a stack trace
    /// (BW-TARGET-001 §6.1: an invalid selector on the CLI, in env or config prints an error and exits).
    /// </summary>
    internal static int? TryCreate(string[] args, TextWriter stdout, TextWriter err, out NwdMcpConfig? config, out PluginClient? client)
    {
        config = null;
        client = null;
        // --help returns before any side effect; the installer runs it once to prove the server starts.
        if (NwdMcpConfig.WantsHelp(args))
        {
            stdout.Write(NwdMcpConfig.Usage(ServerVersion));
            stdout.Flush();
            return 0;
        }
        try
        {
            config = NwdMcpConfig.Load(args);
            // T-35 / D5(b): a tool set left empty (for example --read-only --toolsets code) refuses to start.
            if (config.ReadOnly && ResolveToolMethodsForRegistration(config).Count == 0)
                throw new ArgumentException($"toolsets '{string.Join(",", config.Toolsets)}' leave no tools in read-only mode. " +
                    "Toolsets with read-only tools: " + string.Join(", ", ToolsetRegistrations
                        .Where(r => ToolMethods(r.ToolType).Any(IsReadOnlyTool)).Select(r => r.Name)) + ".");
            client = new PluginClient(config);
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException or OverflowException
            or Newtonsoft.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            config = null;
            err.WriteLine("nwd-mcp: cannot start: " + OneLine(ex.Message));
            err.Flush();
            return InvalidStartupExitCode;
        }
    }

    private static string OneLine(string message)
        => string.Join(" ", message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
}
