using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class FileWriteTools
{
    private readonly PluginClient _client;
    public FileWriteTools(PluginClient client) => _client = client;

    [McpServerTool(Name = "nwd_open_file", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Open a model file (.nwd, .nwf, .nwc, or a CAD or scan type Navisworks reads; not .txt or .asc) in the active Navisworks session, replacing the current document. With discardChanges true, the current file's unsaved changes are lost and cannot be undone; without it, the call refuses while there are unsaved changes. If the confirmed file was still open when the call started, the write confirmation (nwd_switch_target verify=true) moves to the opened file. Waits up to 5 minutes. A file Navisworks cannot read can leave a host dialog open: nwd_health_check then reports modal_dialog and the user must close it.")]
    public Task<string> OpenFile(string path, bool discardChanges = false, CancellationToken ct = default)
        => Call("open_file", new JObject { ["path"] = path, ["discard_changes"] = discardChanges }, ct);

    [McpServerTool(Name = "nwd_import_model", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Bring a model file (.nwd, .nwf, .nwc, or a CAD or scan type Navisworks reads; not .txt or .asc) into the open Navisworks document. mode append (default) adds it as its own model. mode merge combines it into the document. Either mode changes the open document, not the file on disk; to undo, reopen the saved file with nwd_open_file(discardChanges=true), which also discards every other unsaved change. If the confirmed file was still open when the call started, write confirmation moves to the updated document. Waits up to 5 minutes. A file Navisworks cannot read can leave a host dialog open: nwd_health_check then reports modal_dialog and the user must close it.")]
    public Task<string> ImportModel(string path, string mode = "append", CancellationToken ct = default)
        => Call("import_model", new JObject { ["path"] = path, ["mode"] = mode }, ct);

    private async Task<string> Call(string command, JObject p, CancellationToken ct)
    {
        try
        {
            var data = await _client.SendAsync(command, p, PluginClient.FileOperationTimeoutMs, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = ex.Code, message = ex.Message } }, Formatting.None);
        }
    }
}
