using System.Security.Cryptography;
using System.Text;
using Bimwright.Nwd.Shared.Logging;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

[Collection("Call log")]
public sealed class NwdCallLogTests : IDisposable
{
    private readonly string _dir;

    public NwdCallLogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nwd-mcp-log-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(_dir);
        NwdCallLog.DirectoryOverride = _dir;
        NwdCallLog.SetEnabled(false);
    }

    [Fact]
    public void Off_writes_nothing()
    {
        NwdCallLog.Record("get_document_info", "{}", true, 4, null, "{}");
        Assert.False(File.Exists(Path.Combine(_dir, NwdCallLog.FileName)));
    }

    [Fact]
    public void On_records_every_command_and_redacts_send_code()
    {
        NwdCallLog.SetEnabled(true);
        NwdCallLog.Record("health_check", "{}", true, 1, null, "{\"ok\":true}");
        const string script = "secret-script";
        NwdCallLog.Record("send_code", "{\"code\":\"" + script + "\"}", true, 12, null, "{\"ok\":true}");
        NwdCallLog.SetEnabled(false);
        NwdCallLog.Record("hide_items", "{\"ids\":[1]}", true, 3, null, "{}");

        var lines = File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName));
        Assert.Equal(2, lines.Length);
        Assert.Equal("health_check", JObject.Parse(lines[0])["tool"]!.Value<string>());

        var send = JObject.Parse(lines[1]);
        var text = send.ToString();
        Assert.DoesNotContain(script, text);
        Assert.Equal(script.Length, send["params"]!["code_length"]!.Value<int>());
        Assert.Equal(Sha256(script), send["params"]!["code_sha256"]!.Value<string>());
    }

    [Fact]
    public void Send_code_data_is_logged_as_size_and_hash_and_errors_and_results_are_masked()
    {
        NwdCallLog.SetEnabled(true);
        const string data = "{\"client\":\"Synthetic Co\",\"ids\":[1,2]}";
        const string secret = "QWxhZGRpbjpvcGVuIHNlc2FtZQQWxhZGRpbjpvcGVu";
        var paramsJson = new JObject { ["code"] = "x", ["data_json"] = data }.ToString(Newtonsoft.Json.Formatting.None);
        NwdCallLog.Record("send_code", paramsJson, false, 5,
            @"runtime error: InvalidOperationException: ""C:\Users\someone\Documents\model.nwd"" is locked; Bearer " + secret,
            new JObject { ["ok"] = false, ["result"] = @"D:\Projects\Synthetic\out.csv", ["share"] = @"\\fileserver\BIM Projects\Tower A\model.nwd", ["token"] = secret }.ToString(Newtonsoft.Json.Formatting.None));
        NwdCallLog.SetEnabled(false);

        var entry = JObject.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName))));
        var text = entry.ToString();
        Assert.DoesNotContain("Synthetic Co", text);
        Assert.Null(entry["params"]!["data_json"]);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(data), entry["params"]!["data_json_bytes"]!.Value<int>());
        Assert.Equal(Sha256(data), entry["params"]!["data_json_sha256"]!.Value<string>());
        Assert.DoesNotContain("someone", text);
        Assert.DoesNotContain(@"Projects\\Synthetic", text);
        Assert.DoesNotContain(secret, text);
        Assert.Contains("<path>", entry.Value<string>("error"));
        Assert.Contains("InvalidOperationException", entry.Value<string>("error"));
        Assert.Contains("is locked", entry.Value<string>("error"));
        Assert.Contains("<path>", entry.Value<string>("result"));
        Assert.DoesNotContain("fileserver", text);
        Assert.DoesNotContain("Tower A", text);
    }

    // Q9 (rvt-mcp CodeModuleAudit parity): module source, send_code's resolved module source and user skill content are
    // logged as length and SHA-256; a listed module's source is left out of the logged result.
    [Fact]
    public void Q9_module_and_skill_sources_are_logged_as_length_and_hash_only()
    {
        NwdCallLog.SetEnabled(true);
        const string module = "public static class SyntheticModuleSource { }";
        const string skill = "# Synthetic skill body";
        NwdCallLog.Record("nwd_save_code_module", new JObject { ["name"] = "math_helper", ["code"] = module, ["description"] = "d" }.ToString(), true, 1, null, "{\"ok\":true}");
        NwdCallLog.Record("send_code", new JObject
        {
            ["code"] = "x",
            ["resolved_modules"] = new JArray(new JObject { ["name"] = "math_helper", ["code"] = module, ["hash"] = "h", ["requires"] = new JArray() })
        }.ToString(), true, 1, null, "{\"ok\":true}");
        NwdCallLog.Record("nwd_save_skill", new JObject { ["name"] = "my-skill", ["content"] = skill, ["description"] = "d" }.ToString(), true, 1, null, "{\"ok\":true}");
        NwdCallLog.Record("nwd_list_code_modules", "{\"include_code\":true}", true, 1, null,
            new JObject { ["ok"] = true, ["modules"] = new JArray(new JObject { ["name"] = "math_helper", ["hash"] = "h", ["code"] = module }) }.ToString());
        NwdCallLog.SetEnabled(false);

        var lines = File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName)).Select(JObject.Parse).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.All(lines, line => Assert.DoesNotContain("Synthetic", line.ToString()));
        Assert.Equal(module.Length, (int?)lines[0]["params"]?["code_length"]);
        Assert.Equal(Sha256(module), (string?)lines[0]["params"]?["code_sha256"]);
        Assert.Equal("math_helper", (string?)lines[1]["params"]?["resolved_modules"]?[0]?["name"]);
        Assert.Equal(Sha256(module), (string?)lines[1]["params"]?["resolved_modules"]?[0]?["code_sha256"]);
        Assert.Equal(Sha256(skill), (string?)lines[2]["params"]?["content_sha256"]);
        var listed = JObject.Parse(lines[3].Value<string>("result")!);
        Assert.True((bool?)listed["modules"]?[0]?["code_omitted"]);
        Assert.Equal("h", (string?)listed["modules"]?[0]?["hash"]);
    }

    // T-18: a JSON secret used to be replaced pair and all ("},***,"), which broke the JSON of the result.
    [Fact]
    public void Json_secret_is_masked_and_key_kept()
    {
        NwdCallLog.SetEnabled(true);
        NwdCallLog.Record("send_code", "{}", true, 1, null, "{\"ok\":true,\"Password\":\"hunter2-SuperSecret!\",\"n\":1}");

        var result = JObject.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName)))).Value<string>("result")!;
        Assert.DoesNotContain("hunter2", result);
        var json = JObject.Parse(result);
        Assert.Equal("***", json.Value<string>("Password"));
        Assert.Equal(1, json.Value<int>("n"));
    }

    [Fact]
    public void Connection_string_password_is_masked()
    {
        NwdCallLog.SetEnabled(true);
        NwdCallLog.Record("send_code", "{}", true, 1, null, "{\"cs\":\"Server=db;User Id=sa;Password=abc123;PWD = xyz789\"}");

        var result = JObject.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName)))).Value<string>("result")!;
        Assert.DoesNotContain("abc123", result);
        Assert.DoesNotContain("xyz789", result);
        Assert.Contains("Password=***", result);
        Assert.Contains("User Id=sa", result);
    }

    [Fact]
    public void Truncated_result_carries_a_marker()
    {
        NwdCallLog.SetEnabled(true);
        NwdCallLog.Record("get_model_tree", "{}", true, 1, null, new string('x', 5000));

        var result = JObject.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_dir, NwdCallLog.FileName)))).Value<string>("result")!;
        Assert.StartsWith(new string('x', 4000), result);
        Assert.EndsWith("…[truncated, 5000 chars]", result);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public void Request_override_wins_without_changing_host_toggle(bool? requestEnabled, bool hostEnabled)
    {
        NwdCallLog.SetEnabled(hostEnabled);
        NwdCallLog.Record("get_document_info", "{}", true, 1, null, "{}", requestEnabled);
        Assert.Equal(requestEnabled ?? hostEnabled, File.Exists(Path.Combine(_dir, NwdCallLog.FileName)));
        Assert.Equal(hostEnabled, NwdCallLog.Enabled);
    }

    public void Dispose()
    {
        NwdCallLog.SetEnabled(false);
        NwdCallLog.DirectoryOverride = null;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string Sha256(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
