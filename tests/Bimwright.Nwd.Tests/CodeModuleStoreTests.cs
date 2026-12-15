using System.Security.Cryptography;
using System.Text;
using Bimwright.Nwd.Server.CodeModules;
using Bimwright.Nwd.Shared.Scripting;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Owner decision Q9 9.2: the gateway's code module store and the module identity shared with the plug-in
/// (rvt-mcp CodeModuleStore / ScriptModuleRevision parity), in a temporary folder only.
/// </summary>
public sealed class CodeModuleStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-modules-" + Guid.NewGuid().ToString("N"));
    private const string MathCode = "public static class MathHelper { public static int Twice(int n) => n * 2; }";

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private CodeModuleStore Store() => new(_dir);

    private static Task<CodeModuleCompilation> Compiled(CodeModuleSnapshot snapshot, CancellationToken ct)
        => Task.FromResult(new CodeModuleCompilation(2025, ".NET Framework 4.8.9300.0", new[] { "class MathHelper" }));

    private Task<(CodeModuleRecord Record, bool Changed, CodeModuleSnapshot Snapshot, CodeModuleCompilation Validation)> Save(
        string name, string code, string[]? requires = null, string? expected = null, string? description = null)
        => Store().SaveAsync(name, code, description, requires, expected, Compiled);

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false).GetBytes(text))).ToLowerInvariant();

    // Q9 9.2: rvt-mcp's identity, a SHA-256 of the canonical {code_sha256, identity_version, name, requires} JSON, over
    // LF-normalized source, so the same module gets the same hash in both gateways and on Windows or Unix text.
    [Fact]
    public void Q9_module_revision_hash_is_rvt_canonical_identity_over_lf_source()
    {
        var crlf = new ScriptModuleRevision("math_helper", "line1\r\nline2\r\n", new[] { "base_helper" });
        var lf = new ScriptModuleRevision("math_helper", "line1\nline2\n", new[] { "base_helper" });

        Assert.Equal("line1\nline2\n", crlf.Code);
        Assert.Equal(Sha256("line1\nline2\n"), crlf.CodeSha256);
        Assert.Equal(lf.Hash, crlf.Hash);
        Assert.Equal(Sha256("{\"code_sha256\":\"" + crlf.CodeSha256 + "\",\"identity_version\":1,\"name\":\"math_helper\",\"requires\":[\"base_helper\"]}"), crlf.Hash);
        Assert.NotEqual(lf.Hash, new ScriptModuleRevision("math_helper", "line1\nline2\n").Hash);
    }

    [Theory]
    [InlineData("Math")]
    [InlineData("1math")]
    [InlineData("math-helper")]
    [InlineData("con")]
    [InlineData("lpt1")]
    [InlineData("")]
    public void Q9_invalid_module_names_are_refused(string name)
    {
        var ex = Assert.Throws<ScriptContractException>(() => new ScriptModuleRevision(name, MathCode));
        Assert.Equal(ScriptErrorCodes.InputInvalid, ex.ErrorCode);
    }

    [Fact]
    public void Q9_dependencies_must_be_distinct_and_not_self_and_source_within_64_KiB()
    {
        Assert.Equal(ScriptErrorCodes.InputInvalid,
            Assert.Throws<ScriptContractException>(() => new ScriptModuleRevision("a", MathCode, new[] { "b", "b" })).ErrorCode);
        Assert.Equal(ScriptErrorCodes.ModuleCycle,
            Assert.Throws<ScriptContractException>(() => new ScriptModuleRevision("a", MathCode, new[] { "a" })).ErrorCode);
        Assert.Equal(ScriptErrorCodes.ModuleLimitExceeded,
            Assert.Throws<ScriptContractException>(() => new ScriptModuleRevision("a", "//" + new string('x', ScriptLimits.ModuleBytes))).ErrorCode);
    }

    // Q9 9.2: the plug-in recomputes every hash, so a module changed on the way is refused, never compiled.
    [Fact]
    public void Q9_wire_modules_round_trip_and_a_changed_module_or_wrong_order_is_refused()
    {
        var a = new ScriptModuleRevision("a", "public static class A { }");
        var b = new ScriptModuleRevision("b", "public static class B { }", new[] { "a" });
        var wire = ScriptModuleWire.ToWire(new[] { a, b });

        var parsed = ScriptModuleWire.Parse(wire);
        Assert.Equal(new[] { a.Hash, b.Hash }, parsed.Select(m => m.Hash));
        Assert.Empty(ScriptModuleWire.Parse(null));

        var tampered = (JArray)wire.DeepClone();
        tampered[0]!["code"] = "public static class A { static A() { } }";
        Assert.Equal(ScriptErrorCodes.ModuleChanged, Assert.Throws<ScriptContractException>(() => ScriptModuleWire.Parse(tampered)).ErrorCode);

        var reversed = new JArray(wire[1]!.DeepClone(), wire[0]!.DeepClone());
        Assert.Equal(ScriptErrorCodes.InputInvalid, Assert.Throws<ScriptContractException>(() => ScriptModuleWire.Parse(reversed)).ErrorCode);
    }

    [Fact]
    public async Task Q9_save_writes_one_json_file_and_list_reads_it_back_with_dependency_status()
    {
        var saved = await Save("math_helper", MathCode, description: "Doubles numbers");

        Assert.True(saved.Changed);
        var file = Path.Combine(_dir, "math_helper.json");
        Assert.True(File.Exists(file));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        var json = JObject.Parse(File.ReadAllText(file));
        Assert.Equal(saved.Record.Revision.Hash, (string?)json["hash"]);
        Assert.Equal(MathCode, (string?)json["code"]);
        Assert.True((bool?)json["compiled_host"]?["compile_verified"]);
        Assert.Equal(saved.Snapshot.ManifestHash, (string?)json["compiled_host"]?["module_manifest_hash"]);

        var (items, total) = Store().ReadPage("math", 0, 100);
        Assert.Equal(1, total);
        var (record, status) = Assert.Single(items);
        Assert.Equal("current", status);
        Assert.Equal("Doubles numbers", record.Description);
        Assert.Equal(new[] { "class MathHelper" }, record.Signatures.Values<string>());
        Assert.Empty(Store().ReadPage("other", 0, 100).Items);
    }

    // Q9 9.2 (owner decision): expected_hash is optional. A mismatch refuses and changes nothing; omitted replaces.
    [Fact]
    public async Task Q9_save_expected_hash_mismatch_refuses_without_change_and_omitted_hash_replaces()
    {
        var first = await Save("math_helper", MathCode);
        var file = Path.Combine(_dir, "math_helper.json");
        var before = File.ReadAllText(file);

        var wrong = await Assert.ThrowsAsync<ScriptContractException>(() => Save("math_helper", MathCode + " // v2", expected: new string('0', 64)));
        Assert.Equal(ScriptErrorCodes.ModuleConflict, wrong.ErrorCode);
        Assert.Equal(before, File.ReadAllText(file));

        var absent = await Assert.ThrowsAsync<ScriptContractException>(() => Save("new_helper", MathCode, expected: first.Record.Revision.Hash));
        Assert.Equal(ScriptErrorCodes.ModuleConflict, absent.ErrorCode);
        Assert.False(File.Exists(Path.Combine(_dir, "new_helper.json")));

        var matched = await Save("math_helper", MathCode + " // v2", expected: first.Record.Revision.Hash.ToUpperInvariant());
        Assert.True(matched.Changed);
        var replaced = await Save("math_helper", MathCode + " // v3");
        Assert.True(replaced.Changed);
        Assert.NotEqual(matched.Record.Revision.Hash, replaced.Record.Revision.Hash);

        var same = await Save("math_helper", MathCode + " // v3");
        Assert.False(same.Changed);

        Assert.Equal(ScriptErrorCodes.InputInvalid,
            (await Assert.ThrowsAsync<ScriptContractException>(() => Save("math_helper", MathCode, expected: "abc"))).ErrorCode);
    }

    [Fact]
    public async Task Q9_a_failed_compile_check_saves_nothing()
    {
        var ex = await Assert.ThrowsAsync<ScriptContractException>(() => Store().SaveAsync("math_helper", MathCode, null, null, null,
            (_, _) => throw new ScriptContractException(ScriptErrorCodes.CompileFailed, "CS1002")));

        Assert.Equal(ScriptErrorCodes.CompileFailed, ex.ErrorCode);
        Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir).Length > 0);
    }

    // rvt-mcp CheckPersistence: credential-like source or description is never stored.
    [Theory]
    [InlineData("public static class K { const string Key = \"sk-abcdefghijklmnop\"; }", null)]
    [InlineData("public static class K { static string password = \"hunter2\"; }", null)]
    [InlineData("public static class K { }", "Bearer abcdefghij123")]
    [InlineData("public static class K { const string Id = \"AKIAIOSFODNN7EXAMPLE\"; }", null)]
    [InlineData("public static class K { const string Id = \"ASIAIOSFODNN7EXAMPLE\"; }", null)]
    [InlineData("public static class K { const string Pat = \"ghp_1234567890abcdefghij1234567890abcd\"; }", null)]
    [InlineData("public static class K { const string Pat = \"github_pat_11AAAAAA0123456789abcdef_XYZ\"; }", null)]
    [InlineData("public static class K { const string Pem = \"-----BEGIN RSA PRIVATE KEY-----\"; }", null)]
    [InlineData("public static class K { }", "Uses AKIAIOSFODNN7EXAMPLE")]
    public async Task Q9_credential_like_source_or_description_is_not_storable(string code, string? description)
    {
        var ex = await Assert.ThrowsAsync<ScriptContractException>(() => Save("keys", code, description: description));
        Assert.Equal(ScriptErrorCodes.SourceNotStorable, ex.ErrorCode);
        Assert.False(File.Exists(Path.Combine(_dir, "keys.json")));
    }

    [Fact]
    public async Task Q9_resolve_orders_dependencies_first_and_reports_missing_modules()
    {
        await Save("base_helper", "public static class BaseHelper { }");
        await Save("math_helper", MathCode, requires: new[] { "base_helper" });

        var snapshot = Store().Resolve(new[] { "math_helper" });
        Assert.Equal(new[] { "base_helper", "math_helper" }, snapshot.Modules.Select(m => m.Name));

        Assert.Equal(ScriptErrorCodes.ModuleNotFound,
            Assert.Throws<ScriptContractException>(() => Store().Resolve(new[] { "nope" })).ErrorCode);
        Assert.Equal(ScriptErrorCodes.InputInvalid,
            Assert.Throws<ScriptContractException>(() => Store().Resolve(new[] { "math_helper", "math_helper" })).ErrorCode);
        Assert.Equal(ScriptErrorCodes.ModuleNotFound,
            (await Assert.ThrowsAsync<ScriptContractException>(() => Save("other", MathCode, requires: new[] { "missing_dep" }))).ErrorCode);
    }

    [Fact]
    public async Task Q9_dependency_status_turns_changed_when_a_required_module_is_replaced()
    {
        await Save("base_helper", "public static class BaseHelper { }");
        await Save("math_helper", MathCode, requires: new[] { "base_helper" });
        await Save("base_helper", "public static class BaseHelper { public const int One = 1; }");

        var status = Store().ReadPage("", 0, 100).Items.ToDictionary(i => i.Record.Revision.Name, i => i.DependencyStatus);
        Assert.Equal("current", status["base_helper"]);
        Assert.Equal("changed", status["math_helper"]);
    }

    [Fact]
    public async Task Q9_delete_refuses_a_module_in_use_or_a_hash_mismatch_and_removes_it_otherwise()
    {
        var baseModule = await Save("base_helper", "public static class BaseHelper { }");
        await Save("math_helper", MathCode, requires: new[] { "base_helper" });

        Assert.Equal(ScriptErrorCodes.ModuleInUse, Assert.Throws<ScriptContractException>(() => Store().Delete("base_helper", null)).ErrorCode);
        Assert.Equal(ScriptErrorCodes.ModuleConflict,
            Assert.Throws<ScriptContractException>(() => Store().Delete("math_helper", new string('a', 64))).ErrorCode);
        Assert.True(File.Exists(Path.Combine(_dir, "math_helper.json")));

        Store().Delete("math_helper", null);
        Store().Delete("base_helper", baseModule.Record.Revision.Hash);

        Assert.Empty(Directory.GetFiles(_dir, "*.json"));
        Assert.Equal(ScriptErrorCodes.ModuleNotFound, Assert.Throws<ScriptContractException>(() => Store().Delete("math_helper", null)).ErrorCode);
    }

    [Fact]
    public async Task Q9_a_tampered_module_file_is_reported_corrupt_and_left_as_is()
    {
        await Save("math_helper", MathCode);
        var file = Path.Combine(_dir, "math_helper.json");
        var json = JObject.Parse(File.ReadAllText(file));
        json["code"] = MathCode + " // edited by hand";
        File.WriteAllText(file, json.ToString());

        Assert.Equal(ScriptErrorCodes.ModuleStoreCorrupt, Assert.Throws<ScriptContractException>(() => Store().ReadPage("", 0, 10)).ErrorCode);
        Assert.Equal(ScriptErrorCodes.ModuleStoreCorrupt, Assert.Throws<ScriptContractException>(() => Store().Resolve(new[] { "math_helper" })).ErrorCode);
        Assert.Contains("edited by hand", File.ReadAllText(file));
    }

    [Fact]
    public void Q9_list_page_bounds_follow_rvt()
    {
        Assert.Equal(ScriptErrorCodes.InputInvalid, Assert.Throws<ScriptContractException>(() => Store().ReadPage("", -1, 10)).ErrorCode);
        Assert.Equal(ScriptErrorCodes.InputInvalid, Assert.Throws<ScriptContractException>(() => Store().ReadPage("", 0, 0)).ErrorCode);
        Assert.Equal(ScriptErrorCodes.InputInvalid, Assert.Throws<ScriptContractException>(() => Store().ReadPage("", 0, 501)).ErrorCode);
        Assert.Empty(Store().ReadPage("", 0, 500).Items);
    }

    [Fact]
    public async Task Q9_a_linked_module_folder_is_refused()
    {
        var target = Path.Combine(_dir, "target");
        Directory.CreateDirectory(target);
        var link = Path.Combine(_dir, "link");
        Directory.CreateSymbolicLink(link, target);
        try
        {
            var store = new CodeModuleStore(link);
            var ex = await Assert.ThrowsAsync<ScriptContractException>(() => store.SaveAsync("math_helper", MathCode, null, null, null, Compiled));
            Assert.Equal(ScriptErrorCodes.ModuleStoreCorrupt, ex.ErrorCode);
            Assert.Empty(Directory.GetFiles(target));
        }
        finally { Directory.Delete(link); }
    }
}
