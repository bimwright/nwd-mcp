using Bimwright.Nwd.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

// Capture the running gateway before initialize/tools/list can be served.
// --help prints the options and exits 0; an invalid setting prints one line to stderr and exits with code 2.
if (Program.TryCreate(args, System.Console.Out, System.Console.Error, out var loaded, out var client) is { } exitCode)
    return exitCode;
var config = loaded!;
var pluginClient = client!;
// stdout is the MCP transport; diagnostics go to stderr.
if (Bimwright.Nwd.Shared.Logging.LogRetentionPolicy.KeepAll)
    System.Console.Error.WriteLine(Bimwright.Nwd.Shared.Logging.LogRetentionPolicy.StartupNotice);
Bimwright.Nwd.Shared.Logging.NwdCallLog.Maintain();

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton(config);
builder.Services.AddSingleton<ServerState>();
builder.Services.AddSingleton(pluginClient);

var responseBudget = ResponseBudget.CreateDefault(
    new ResponseSpillWriter(config.SpillRetentionHours), ResponseSizePolicy.Limits.From(config));
var callLog = new ToolCallLog(config.EnableCallLog);

var mcp = builder.Services
    .AddMcpServer(Program.ConfigureMcpServerOptions)
    .WithStdioServerTransport();
mcp = ToolArgumentGuard.AddCallFilter(mcp, pluginClient, responseBudget, callLog);
mcp = Program.RegisterToolsets(mcp, config, pluginClient.GatewayIdentity);
// SKILL-BUNDLED: generated from the tools registered above, so a skill names only those.
mcp = NwdSkills.Register(mcp, config);

await builder.Build().RunAsync();
return 0;
