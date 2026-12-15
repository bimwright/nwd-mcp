using System.Diagnostics;
using Bimwright.Nwd.Server;

namespace Bimwright.Nwd.Tests;

// BW-TARGET-001 §6.1: an invalid start-up setting prints an error and exits; it is not an unhandled exception.
[Collection("Process environment")]
public sealed class StartupErrorTests
{
    [Fact]
    public void Invalid_target_selector_reports_one_line_and_exit_code_2()
    {
        var err = new StringWriter();

        var code = Program.TryCreate(new[] { "--target", "garbage" }, TextWriter.Null, err, out var config, out var client);

        Assert.Equal(2, code);
        Assert.Null(config);
        Assert.Null(client);
        var lines = err.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.StartsWith("nwd-mcp: cannot start: ", lines[0]);
        Assert.Contains("target selector", lines[0]);
    }

    // T-35 / D5(b): refuse when the tool set is empty. Under --read-only, "code" and the *_write toolsets have no tools,
    // and the server started with none (tools/list: "Method 'tools/list' is not available").
    [Theory]
    [InlineData("code")]
    [InlineData("files_write,visibility")]
    public void Toolsets_that_leave_no_tool_under_read_only_refuse_to_start(string toolsets)
    {
        var err = new StringWriter();

        var code = Program.TryCreate(new[] { "--read-only", "--toolsets", toolsets }, TextWriter.Null, err, out var config, out _);

        Assert.Equal(2, code);
        Assert.Null(config);
        Assert.Contains($"toolsets '{toolsets}' leave no tools in read-only mode. Toolsets with read-only tools: meta, files, query,", err.ToString());
    }

    [Fact]
    public void Read_only_toolsets_with_a_read_only_tool_start()
    {
        var code = Program.TryCreate(new[] { "--read-only", "--toolsets", "code,query" }, TextWriter.Null, TextWriter.Null, out var config, out _);

        Assert.Null(code);
        Assert.NotNull(config);
    }

    [Fact] // FC-TGT-06, T-15: `--target ""` is not auto
    public void Empty_target_selector_refuses_to_start()
    {
        var err = new StringWriter();

        var code = Program.TryCreate(new[] { "--target", "" }, TextWriter.Null, err, out _, out _);

        Assert.Equal(2, code);
        Assert.Contains("an empty target selector is not valid", err.ToString());
    }

    [Fact]
    public void Corrupt_config_file_reports_one_line_and_exit_code_2()
    {
        var path = Path.Combine(Path.GetTempPath(), "nwd-startup-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ \"readOnly\": ");
        try
        {
            var err = new StringWriter();

            var code = Program.TryCreate(new[] { "--config", path }, TextWriter.Null, err, out _, out _);

            Assert.Equal(2, code);
            Assert.Single(err.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Help_lists_every_option_and_exits_0_before_reading_the_configuration()
    {
        var stdout = new StringWriter();
        var err = new StringWriter();

        // An invalid selector next to --help is not read: --help returns first.
        var code = Program.TryCreate(new[] { "--target", "garbage", "--help" }, stdout, err, out var config, out var client);

        Assert.Equal(0, code);
        Assert.Null(config);
        Assert.Null(client);
        Assert.Equal("", err.ToString());
        foreach (var (flag, _) in NwdMcpConfig.KnownOptions)
            Assert.Contains(flag, stdout.ToString());
    }

    // The installer starts the server once with --help and needs exit code 0 (scripts/install.ps1,
    // Test-ServerExecutable). Stdin stays open here, as in a console: --help must not start the MCP server.
    [Fact]
    public void Server_process_with_help_exits_0_without_serving_mcp()
    {
        var startInfo = ServerStartInfo("--help", out var profile);
        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start nwd-mcp server.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20_000))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("server --help did not exit; it is waiting for MCP messages on stdin");
            }

            Assert.Equal(0, process.ExitCode);
            Assert.Contains("--read-only", stdoutTask.GetAwaiter().GetResult());
            Assert.DoesNotContain("transport reading messages", stderrTask.GetAwaiter().GetResult());
        }
        finally { profile.Delete(recursive: true); }
    }

    private static ProcessStartInfo ServerStartInfo(string arguments, out DirectoryInfo profile)
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(serverAssembly);
        foreach (var argument in arguments.Split(' '))
            startInfo.ArgumentList.Add(argument);
        foreach (var key in startInfo.Environment.Keys.Where(k => k.StartsWith("BIMWRIGHT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        profile = Directory.CreateTempSubdirectory("nwd-startup-");
        startInfo.Environment["LOCALAPPDATA"] = profile.FullName;
        return startInfo;
    }

    [Fact]
    public void Server_process_with_an_invalid_selector_exits_2_without_a_stack_trace()
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(serverAssembly);
        startInfo.ArgumentList.Add("--target");
        startInfo.ArgumentList.Add("garbage");
        foreach (var key in startInfo.Environment.Keys.Where(k => k.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        var profile = Directory.CreateTempSubdirectory("nwd-startup-error-");
        startInfo.Environment["LOCALAPPDATA"] = profile.FullName;

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start nwd-mcp server.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("server did not exit on an invalid target selector");
            }
            var stderr = stderrTask.GetAwaiter().GetResult();

            Assert.Equal(2, process.ExitCode);
            Assert.Contains("nwd-mcp: cannot start: ", stderr);
            Assert.DoesNotContain("Unhandled exception", stderr);
            Assert.DoesNotContain("   at ", stderr);
            Assert.Equal("", stdoutTask.GetAwaiter().GetResult());   // stdout is the MCP transport
        }
        finally { profile.Delete(recursive: true); }
    }
}
