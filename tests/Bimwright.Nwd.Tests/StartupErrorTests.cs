using System.Diagnostics;
using Bimwright.Nwd.Server;

namespace Bimwright.Nwd.Tests;

// BW-TARGET-001 §6.1: an invalid start-up setting prints an error and exits; it is not an unhandled exception.
public sealed class StartupErrorTests
{
    [Fact]
    public void Invalid_target_selector_reports_one_line_and_exit_code_2()
    {
        var err = new StringWriter();

        var code = Program.TryCreate(new[] { "--target", "garbage" }, err, out var config, out var client);

        Assert.Equal(2, code);
        Assert.Null(config);
        Assert.Null(client);
        var lines = err.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.StartsWith("nwd-mcp: cannot start: ", lines[0]);
        Assert.Contains("target selector", lines[0]);
    }

    [Fact]
    public void Corrupt_config_file_reports_one_line_and_exit_code_2()
    {
        var path = Path.Combine(Path.GetTempPath(), "nwd-startup-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ \"readOnly\": ");
        try
        {
            var err = new StringWriter();

            var code = Program.TryCreate(new[] { "--config", path }, err, out _, out _);

            Assert.Equal(2, code);
            Assert.Single(err.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally { File.Delete(path); }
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
