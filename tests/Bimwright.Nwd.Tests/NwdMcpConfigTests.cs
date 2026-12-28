using Bimwright.Nwd.Server;

namespace Bimwright.Nwd.Tests;

[Collection("Process environment")]
public sealed class NwdMcpConfigTests
{
    [Fact]
    public void CliOverridesEnvironmentAndJson()
    {
        using var scope = new EnvScope()
            .Set("BIMWRIGHT_NWD_READ_ONLY", "true")
            .Set("BIMWRIGHT_NWD_TOOLSETS", "query,meta");

        var path = TempJson("""
        { "readOnly": false, "toolsets": ["query"], "timeoutMs": 1000, "maxResponseBytes": 2048 }
        """);

        var config = NwdMcpConfig.Load(new[]
        {
            "--config", path,
            "--toolsets", "all",
            "--timeout-ms", "30000",
            "--max-response-bytes", "10485760"
        });

        Assert.Contains("all", config.Toolsets);          // CLI wins over env+json
        Assert.Equal(30000, config.TimeoutMs);
        Assert.Equal(10485760, config.MaxResponseBytes);
    }

    [Fact]
    public void EnvOverridesJson()
    {
        using var scope = new EnvScope().Set("BIMWRIGHT_NWD_READ_ONLY", "true");
        var path = TempJson("""{ "readOnly": false }""");
        var config = NwdMcpConfig.Load(new[] { "--config", path });
        Assert.True(config.ReadOnly);                      // env beats json
    }

    [Fact]
    public void SendCodeIsEnabledByDefault()
    {
        using var scope = new EnvScope().Set("BIMWRIGHT_NWD_ENABLE_SEND_CODE", null);
        Assert.True(NwdMcpConfig.Load(Array.Empty<string>()).EnableSendCode);
    }

    [Fact]
    public void DisableSendCodeFlagTurnsItOff()
    {
        using var scope = new EnvScope().Set("BIMWRIGHT_NWD_ENABLE_SEND_CODE", null);
        Assert.False(NwdMcpConfig.Load(new[] { "--disable-send-code" }).EnableSendCode);
    }

    [Fact]
    public void ToolBakerIsEnabledByDefault()
        => Assert.True(NwdMcpConfig.Load(Array.Empty<string>()).EnableToolBaker);

    [Fact]
    public void DefaultsAreSafe()
    {
        var c = NwdMcpConfig.Load(Array.Empty<string>());
        Assert.False(c.ReadOnly);
        Assert.Equal(30000, c.TimeoutMs);
        Assert.Equal(10 * 1024 * 1024, c.MaxResponseBytes);
        Assert.Empty(c.Toolsets);
    }

    private static string TempJson(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "nwd-mcp-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void CallLogDefaultsOffAndRespectsJsonEnvironmentAndCliPrecedence()
    {
        using var scope = new EnvScope().Set("BIMWRIGHT_NWD_ENABLE_CALL_LOG", null);
        Assert.False(NwdMcpConfig.Load(Array.Empty<string>()).EnableCallLog);
        var path = TempJson("""{ "enableCallLog": true }""");
        try
        {
            Assert.True(NwdMcpConfig.Load(new[] { "--config", path }).EnableCallLog);
            scope.Set("BIMWRIGHT_NWD_ENABLE_CALL_LOG", "false");
            Assert.False(NwdMcpConfig.Load(new[] { "--config", path }).EnableCallLog);
            Assert.True(NwdMcpConfig.Load(new[] { "--config", path, "--enable-call-log" }).EnableCallLog);
            scope.Set("BIMWRIGHT_NWD_ENABLE_CALL_LOG", "true");
            Assert.False(NwdMcpConfig.Load(new[] { "--config", path, "--disable-call-log" }).EnableCallLog);
            Assert.False(NwdMcpConfig.Load(new[] { "--enable-call-log", "--disable-call-log" }).EnableCallLog);
            Assert.True(NwdMcpConfig.Load(new[] { "--disable-call-log", "--enable-call-log" }).EnableCallLog);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DisableUpdateCheckFollowsSharedConfigThenJsonThenEnvThenCliPrecedence()
    {
        var localAppData = Path.Combine(Path.GetTempPath(), "nwd-update-optout-" + Guid.NewGuid().ToString("N"));
        var sharedDir = Path.Combine(localAppData, "Bimwright", "nwd-mcp");
        Directory.CreateDirectory(sharedDir);
        var sharedPath = Path.Combine(sharedDir, "nwdmcp.config.json");
        var explicitConfig = TempJson("""{ "disableUpdateCheck": false }""");
        using var scope = new EnvScope()
            .Set("LOCALAPPDATA", localAppData)
            .Set("BIMWRIGHT_DISABLE_UPDATE_CHECK", null);
        try
        {
            Assert.False(NwdMcpConfig.Load(Array.Empty<string>()).DisableUpdateCheck);

            File.WriteAllText(sharedPath, """{ "disableUpdateCheck": true }""");
            Assert.True(NwdMcpConfig.Load(Array.Empty<string>()).DisableUpdateCheck);
            Assert.False(NwdMcpConfig.Load(new[] { "--config", explicitConfig }).DisableUpdateCheck);

            scope.Set("BIMWRIGHT_DISABLE_UPDATE_CHECK", "1");
            Assert.True(NwdMcpConfig.Load(new[] { "--config", explicitConfig }).DisableUpdateCheck);
            Assert.False(NwdMcpConfig.Load(new[] { "--config", explicitConfig, "--enable-update-check" }).DisableUpdateCheck);

            scope.Set("BIMWRIGHT_DISABLE_UPDATE_CHECK", "0");
            Assert.False(NwdMcpConfig.Load(Array.Empty<string>()).DisableUpdateCheck);
            Assert.True(NwdMcpConfig.Load(new[] { "--disable-update-check" }).DisableUpdateCheck);
            Assert.False(NwdMcpConfig.Load(new[] { "--disable-update-check", "--enable-update-check" }).DisableUpdateCheck);
        }
        finally
        {
            if (File.Exists(explicitConfig)) File.Delete(explicitConfig);
            if (Directory.Exists(localAppData)) Directory.Delete(localAppData, true);
        }
    }

    [Fact]
    public void DataPathsRespectDisposableLocalAppData()
    {
        var root = Path.Combine(Path.GetTempPath(), "nwd-data-" + Guid.NewGuid().ToString("N"));
        using var scope = new EnvScope().Set("LOCALAPPDATA", root);
        var config = new NwdMcpConfig();
        Assert.Equal(Path.Combine(root, "Bimwright", "nwd-mcp"), config.DescriptorDirectory);
        Assert.Equal(Path.Combine(config.DescriptorDirectory, "baked"), config.BakeDirectory);
    }

    private static EnvScope ClearResponseEnv() => new EnvScope()
        .Set("BIMWRIGHT_NWD_ENABLE_RESPONSE_GUARD", null)
        .Set("BIMWRIGHT_NWD_RESPONSE_WARN_BYTES", null)
        .Set("BIMWRIGHT_NWD_RESPONSE_STRONG_WARN_BYTES", null)
        .Set("BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES", null)
        .Set("BIMWRIGHT_NWD_MAX_RESPONSE_BYTES", null)
        .Set("BIMWRIGHT_NWD_SPILL_RETENTION_HOURS", null);

    [Fact]
    public void ResponseGuardIsOnWithFamilyDefaultsAndSpillKeeps36Hours()
    {
        using var scope = ClearResponseEnv();
        var config = NwdMcpConfig.Load(Array.Empty<string>());
        Assert.True(config.EnableResponseGuard);
        Assert.Equal(64 * 1024, config.ResponseWarnBytes);
        Assert.Equal(256 * 1024, config.ResponseStrongWarnBytes);
        Assert.Equal(1024 * 1024, config.ResponseBudgetBytes);
        Assert.Equal(36, config.SpillRetentionHours);
    }

    [Fact]
    public void ResponseGuardAndSpillSettingsFollowCliEnvJsonPrecedence()
    {
        using var scope = ClearResponseEnv();
        var path = TempJson("""
        { "enableResponseGuard": false, "responseWarnBytes": 2048, "responseStrongWarnBytes": 4096,
          "responseBudgetBytes": 8192, "spillRetentionHours": 12 }
        """);
        try
        {
            var json = NwdMcpConfig.Load(new[] { "--config", path });
            Assert.False(json.EnableResponseGuard);
            Assert.Equal(2048, json.ResponseWarnBytes);
            Assert.Equal(4096, json.ResponseStrongWarnBytes);
            Assert.Equal(8192, json.ResponseBudgetBytes);
            Assert.Equal(12, json.SpillRetentionHours);

            scope.Set("BIMWRIGHT_NWD_ENABLE_RESPONSE_GUARD", "1")
                .Set("BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES", "16384")
                .Set("BIMWRIGHT_NWD_SPILL_RETENTION_HOURS", "24");
            var env = NwdMcpConfig.Load(new[] { "--config", path });
            Assert.True(env.EnableResponseGuard);
            Assert.Equal(16384, env.ResponseBudgetBytes);
            Assert.Equal(24, env.SpillRetentionHours);

            var cli = NwdMcpConfig.Load(new[]
            {
                "--config", path, "--disable-response-guard", "--response-warn-bytes", "1024",
                "--response-strong-warn-bytes", "3000", "--response-budget-bytes", "32768",
                "--spill-retention-hours", "48"
            });
            Assert.False(cli.EnableResponseGuard);
            Assert.Equal(1024, cli.ResponseWarnBytes);
            Assert.Equal(3000, cli.ResponseStrongWarnBytes);
            Assert.Equal(32768, cli.ResponseBudgetBytes);
            Assert.Equal(48, cli.SpillRetentionHours);
            scope.Set("BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES", null);
            Assert.True(NwdMcpConfig.Load(new[] { "--disable-response-guard", "--enable-response-guard" }).EnableResponseGuard);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("8761")]
    [InlineData("")]
    public void InvalidSpillRetentionFallsBackTo36(string value)
    {
        using var scope = ClearResponseEnv();
        Assert.Equal(36, NwdMcpConfig.Load(new[] { "--spill-retention-hours", value }).SpillRetentionHours);
        scope.Set("BIMWRIGHT_NWD_SPILL_RETENTION_HOURS", value);
        Assert.Equal(36, NwdMcpConfig.Load(Array.Empty<string>()).SpillRetentionHours);
    }

    // T-30: a value flag never swallows the next flag (`--timeout-ms --read-only` used to drop read-only silently).
    [Theory]
    [InlineData("--timeout-ms --read-only")]
    [InlineData("--max-response-bytes --read-only")]
    [InlineData("--response-budget-bytes --read-only")]
    [InlineData("--toolsets --read-only")]
    [InlineData("--target --read-only")]
    [InlineData("--config --read-only")]
    [InlineData("--spill-retention-hours --read-only")]
    [InlineData("--read-only --timeout-ms")]
    [InlineData("--target")]
    public void Value_flag_without_value_refuses_to_start(string commandLine)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(commandLine.Split(' ')));
        Assert.Contains("requires a value", ex.Message);
    }

    // T-34: a zero or negative timeout started and only failed later, on each call, as the agent's INVALID_ARGUMENT.
    [Theory]
    [InlineData("cli", "0")]
    [InlineData("cli", "-5")]
    [InlineData("env", "0")]
    [InlineData("json", "-1")]
    public void NonPositiveTimeoutFailsAtStartup(string source, string value)
    {
        using var scope = ClearResponseEnv().Set("BIMWRIGHT_NWD_TIMEOUT_MS", source == "env" ? value : null);
        var path = TempJson(source == "json" ? $$"""{ "timeoutMs": {{value}} }""" : "{}");
        try
        {
            var args = source == "cli" ? new[] { "--config", path, "--timeout-ms", value } : new[] { "--config", path };
            var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(args));
            Assert.Contains($"timeoutMs must be a positive number of milliseconds (got {value})", ex.Message);
        }
        finally { File.Delete(path); }
    }

    // T-32: invalid environment and config values used to be ignored or read as false.
    [Theory]
    [InlineData("garbage")]
    [InlineData("y")]
    [InlineData("enabled")]
    public void Invalid_boolean_env_refuses_to_start(string value)
    {
        using var scope = ClearResponseEnv().Set("BIMWRIGHT_NWD_READ_ONLY", value);
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(Array.Empty<string>()));
        Assert.Contains($"BIMWRIGHT_NWD_READ_ONLY must be 1/true/yes/on or 0/false/no/off (got '{value}')", ex.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("false")]
    [InlineData("NO")]
    [InlineData(" off ")]
    [InlineData("")]
    public void False_or_empty_boolean_env_starts_writable(string value)
    {
        using var scope = ClearResponseEnv().Set("BIMWRIGHT_NWD_READ_ONLY", value);
        Assert.False(NwdMcpConfig.Load(Array.Empty<string>()).ReadOnly);
    }

    [Theory]
    [InlineData("BIMWRIGHT_NWD_TIMEOUT_MS", "abc")]
    [InlineData("BIMWRIGHT_NWD_TIMEOUT_MS", "99999999999")]
    [InlineData("BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES", "abc")]
    public void Invalid_integer_env_refuses_to_start(string name, string value)
    {
        using var scope = ClearResponseEnv().Set("BIMWRIGHT_NWD_TIMEOUT_MS", null).Set(name, value);
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(Array.Empty<string>()));
        Assert.Contains($"{name} must be an integer (got '{value}')", ex.Message);
    }

    [Fact]
    public void Missing_config_file_refuses_to_start()
    {
        using var scope = ClearResponseEnv();
        var path = Path.Combine(Path.GetTempPath(), "nwd-missing-" + Guid.NewGuid().ToString("N") + ".json");
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { "--config", path }));
        Assert.Contains("does not exist", ex.Message);
    }

    [Theory]
    [InlineData("""{ "readonly": true }""", "unknown config key 'readonly' (did you mean 'readOnly'?)")]
    [InlineData("""{ "bogus": 1 }""", "unknown config key 'bogus'")]
    [InlineData("""{ "readOnly": "yes" }""", "config key 'readOnly' must be true or false")]
    [InlineData("""{ "readOnly": null }""", "config key 'readOnly' must be true or false")]
    [InlineData("""{ "timeoutMs": "abc" }""", "config key 'timeoutMs' must be an integer")]
    [InlineData("""{ "timeoutMs": 1.5 }""", "config key 'timeoutMs' must be an integer")]
    [InlineData("""{ "timeoutMs": 99999999999 }""", "config key 'timeoutMs' must be an integer")]
    [InlineData("""{ "toolsets": "query" }""", "config key 'toolsets' must be an array of strings")]
    [InlineData("""{ "target": {} }""", "config key 'target' must be a string")] // review nit 8: was an InvalidCastException without the key
    [InlineData("""{ "target": ["pid:1"] }""", "config key 'target' must be a string")]
    public void Invalid_config_key_or_value_refuses_to_start(string json, string expected)
    {
        using var scope = ClearResponseEnv();
        var path = TempJson(json);
        try
        {
            var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { "--config", path }));
            Assert.Contains(expected, ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Config_values_written_as_strings_are_still_read()
    {
        using var scope = ClearResponseEnv().Set("BIMWRIGHT_NWD_READ_ONLY", null).Set("BIMWRIGHT_NWD_TIMEOUT_MS", null);
        var path = TempJson("""{ "readOnly": "true", "timeoutMs": "45000", "toolsets": ["query"] }""");
        try
        {
            var config = NwdMcpConfig.Load(new[] { "--config", path });
            Assert.True(config.ReadOnly);
            Assert.Equal(45000, config.TimeoutMs);
            Assert.Equal(new[] { "query" }, config.Toolsets);
        }
        finally { File.Delete(path); }
    }

    // Review of 3a84ca1: a token no option takes was ignored, so `--enable-send-code false` turned send_code on
    // and `--read-only no` stayed read-only without a word.
    [Theory]
    [InlineData("--enable-send-code false")]
    [InlineData("--read-only no")]
    [InlineData("--timeout-ms 5000 extra")]
    public void Stray_argument_refuses_to_start(string commandLine)
    {
        using var scope = ClearResponseEnv();
        var args = commandLine.Split(' ');
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(args));
        Assert.Contains($"unexpected argument '{args[^1]}'", ex.Message);
    }

    // D5(b), T-35: --toolsets naming no known toolset started a gateway with no tools at all.
    [Theory]
    [InlineData("querry")]
    [InlineData("querry,selectoin")]
    [InlineData(",")]
    public void Toolsets_naming_no_known_toolset_refuse_to_start(string toolsets)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { "--toolsets", toolsets }));
        Assert.Contains("names no known toolset", ex.Message);
        Assert.Contains("query", ex.Message);
    }

    [Fact]
    public void Toolsets_with_one_known_name_start_with_it() // D5(b): unknown names next to a known one are still dropped
    {
        using var scope = ClearResponseEnv();
        var config = NwdMcpConfig.Load(new[] { "--toolsets", "query,querry" });
        Assert.Equal(new[] { "query" }, ToolsetFilter.Resolve(config).ToArray());
    }

    // T-31: an unknown or malformed flag used to be ignored, so `--read-only=true` started a writable gateway.
    [Theory]
    [InlineData("--read-only=true")]
    [InlineData("--READ-ONLY")]
    [InlineData("-read-only")]
    [InlineData("--disable-toolbaker=true")]
    [InlineData("--target=pid:38800")]
    [InlineData("--bogus")]
    [InlineData("-x")]
    public void Unknown_or_malformed_flags_refuse_to_start(string flag)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { "--read-only", flag }));
        Assert.Contains($"unknown option '{flag}'", ex.Message);
    }

    [Theory]
    [InlineData("--read-only=true", "Use '--read-only'")]
    [InlineData("--READ-ONLY", "did you mean '--read-only'?")]
    [InlineData("-read-only", "did you mean '--read-only'?")]
    [InlineData("--target=pid:38800", "Use '--target'")]
    [InlineData("--bogus", "nwd-mcp --help")]
    public void Unknown_option_message_names_the_option_to_use(string flag, string expected)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { flag }));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Every_listed_option_is_accepted()
    {
        using var scope = ClearResponseEnv();
        var config = TempJson("{}");
        try
        {
            var values = new Dictionary<string, string>
            {
                ["<path>"] = config, ["[true|false]"] = "true", ["<csv>"] = "all", ["<selector>"] = "auto",
            };
            var numbers = new Dictionary<string, string>
            {
                ["--timeout-ms"] = "30000", ["--max-response-bytes"] = "10485760", ["--response-warn-bytes"] = "65536",
                ["--response-strong-warn-bytes"] = "262144", ["--response-budget-bytes"] = "1048576", ["--spill-retention-hours"] = "36",
            };
            foreach (var (flag, value) in NwdMcpConfig.KnownOptions)
            {
                var args = value is null ? new[] { flag } : new[] { flag, value == "<n>" ? numbers[flag] : values[value] };
                NwdMcpConfig.Load(args);   // throws on an option the parser does not know
            }
        }
        finally { File.Delete(config); }
    }

    [Theory]
    [InlineData("--timeout-ms", "abc")]
    [InlineData("--max-response-bytes", "1e6")]
    [InlineData("--response-warn-bytes", "64KiB")]
    [InlineData("--response-strong-warn-bytes", "")]
    public void Non_integer_value_refuses_to_start(string flag, string value)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { flag, value }));
        Assert.Contains(flag + " requires an integer", ex.Message);
    }

    [Theory]
    [InlineData("--response-warn-bytes", "300000")]      // above the strong warning
    [InlineData("--response-budget-bytes", "20000000")]  // above maxResponseBytes
    [InlineData("--response-warn-bytes", "512")]         // below 1024
    public void MisorderedResponseLimitsFailAtStartup(string flag, string value)
    {
        using var scope = ClearResponseEnv();
        var ex = Assert.Throws<ArgumentException>(() => NwdMcpConfig.Load(new[] { flag, value }));
        Assert.Contains("responseWarnBytes <= responseStrongWarnBytes", ex.Message);
    }
}

// Tests that set BIMWRIGHT_NWD_* variables (some to invalid values) or read them through NwdMcpConfig.Load
// run alone, so one class's invalid value never reaches another class's Load.
[CollectionDefinition("Process environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection { }

internal sealed class EnvScope : IDisposable
{
    private readonly Dictionary<string, string?> previous = new(StringComparer.OrdinalIgnoreCase);
    public EnvScope Set(string name, string? value)
    {
        if (!previous.ContainsKey(name)) previous[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        return this;
    }
    public void Dispose()
    {
        foreach (var pair in previous)
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
    }
}
