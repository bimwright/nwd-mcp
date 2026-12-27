using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Files;
using Bimwright.Nwd.Shared.Security;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Host-free path hardening tests for <see cref="LocalModelFile"/> (rvt-mcp ExportPathPolicy parity).
/// Named <c>LocalModelFileHardeningTests</c> because <c>LocalModelFileTests</c> already exists in <c>RecentFilesTests.cs</c>.
/// </summary>
public sealed class LocalModelFileHardeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-local-file-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;

    public LocalModelFileHardeningTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "model.nwd");
        File.WriteAllText(_file, "synthetic-model");
    }

    // T-01: an empty file cannot be a model; one Navisworks cannot read can leave a dialog open for 5 minutes.
    [Fact]
    public void Empty_file_is_rejected_before_navisworks_sees_it()
    {
        var empty = Path.Combine(_dir, "empty.nwd");
        File.WriteAllBytes(empty, Array.Empty<byte>());

        var check = LocalModelFile.CheckModel(empty);

        Assert.False(check.Ok);
        Assert.Equal("INVALID_ARGUMENT", check.Code);
        Assert.Equal("file is empty (0 bytes), so it is not a model Navisworks can read.", check.Message);
    }

    // T-01 / D3: Navisworks reads .txt and .asc as ASCII laser scans; a plain text file left a dialog and a
    // 300 s wait. Other types are refused because Navisworks has no reader for them.
    [Theory]
    [InlineData("notes.txt", "'.txt' files are refused")]
    [InlineData("scan.ASC", "'.asc' files are refused")]
    [InlineData("setup.exe", "'.exe' is not a file type Navisworks opens")]
    [InlineData("report.docx", "'.docx' is not a file type Navisworks opens")]
    [InlineData("model", "'model' has no file extension")]
    public void Unsupported_file_type_is_rejected(string name, string expected)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "synthetic");

        var check = LocalModelFile.CheckModel(path);

        Assert.False(check.Ok);
        Assert.Equal("INVALID_ARGUMENT", check.Code);
        Assert.Contains(expected, check.Message);
        Assert.Contains(".nwd, .nwf, .nwc", check.Message);
    }

    [Theory]
    [InlineData("site.NWD")]
    [InlineData("site.nwf")]
    [InlineData("site.nwc")]
    [InlineData("site.ifc")]
    [InlineData("site.rvt")]
    [InlineData("site.dwg")]
    [InlineData("part.CATPart")]
    [InlineData("part.x_t")]
    [InlineData("part.xmt_txt")]
    [InlineData("scan.rcp")]
    [InlineData("scan.pts")]
    public void Supported_file_types_pass_case_insensitively(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "synthetic");

        var check = LocalModelFile.CheckModel(path);

        Assert.True(check.Ok, check.Message);
    }

    [Fact]
    public void Model_check_passes_a_valid_model_file()
    {
        var check = LocalModelFile.CheckModel(_file);

        Assert.True(check.Ok, check.Message);
        Assert.Equal(Path.GetFullPath(_file), check.FullPath);
    }

    // T-22: the old message said discard_changes, which the argument guard of nwd_open_file refuses.
    [Fact]
    public void Unsaved_changes_message_names_the_mcp_parameter()
    {
        Assert.Contains("discardChanges=true", LocalModelFile.UnsavedChangesMessage);
        Assert.DoesNotContain("discard_changes", LocalModelFile.UnsavedChangesMessage);
    }

    [Fact]
    public void Valid_local_file_passes_and_returns_canonical_full_path()
    {
        var check = LocalModelFile.Check(_file);
        Assert.True(check.Ok);
        Assert.Equal(Path.GetFullPath(_file), check.FullPath);
        Assert.Equal("", check.Code);
    }

    [Fact]
    public void Missing_local_file_returns_file_not_found()
    {
        var missing = Path.Combine(_dir, "does-not-exist.nwd");
        var check = LocalModelFile.Check(missing);
        Assert.False(check.Ok);
        Assert.Equal("FILE_NOT_FOUND", check.Code);
        Assert.Equal(Path.GetFullPath(missing), check.FullPath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\a.nwd")]
    [InlineData("//server/share/a.nwd")]
    [InlineData(@"\\?\UNC\server\share\a.nwd")]
    [InlineData(@"\\.\NUL")]
    [InlineData(@"\\?\C:\models\a.nwd")]
    [InlineData(@"C:\models\a.nwd:stream")]
    [InlineData(@"C:\models\a.nwd:$DATA")]
    [InlineData(@"C:\models\*.nwd")]
    [InlineData(@"C:\models\a?.nwd")]
    [InlineData("C:\\models\\a\"b.nwd")]
    [InlineData(@"C:\models\a<b.nwd")]
    [InlineData(@"C:\models\a>b.nwd")]
    [InlineData(@"C:\models\a|b.nwd")]
    [InlineData(@"C:\models\a.nwd.")]
    [InlineData(@"C:\models\")]
    [InlineData("C:/models/")]
    [InlineData(@"C:\models\.")]
    [InlineData(@"C:\models\..")]
    [InlineData("model.nwd")]
    [InlineData(@"sub\model.nwd")]
    [InlineData(@"\model.nwd")]
    [InlineData("C:model.nwd")]
    public void Disallowed_paths_are_rejected_with_invalid_argument(string? badPath)
    {
        var check = LocalModelFile.Check(badPath);
        Assert.False(check.Ok);
        Assert.Equal("INVALID_ARGUMENT", check.Code);
    }

    [Theory]
    [InlineData("C:\\models\\a\0.nwd")]
    [InlineData("C:\\models\\a\n.nwd")]
    [InlineData("C:\\models\\a\r.nwd")]
    [InlineData("\tC:\\models\\a.nwd")]
    public void Control_and_nul_characters_are_rejected(string badPath)
    {
        var check = LocalModelFile.Check(badPath);
        Assert.False(check.Ok);
        Assert.Equal("INVALID_ARGUMENT", check.Code);
    }

    [Fact]
    public void Directory_symlink_traversal_is_rejected_with_invalid_argument()
    {
        var targetDir = Path.Combine(_dir, "real-models");
        Directory.CreateDirectory(targetDir);
        var realFile = Path.Combine(targetDir, "site.nwd");
        File.WriteAllText(realFile, "x");
        var linkDir = Path.Combine(_dir, "linked-models");
        Directory.CreateSymbolicLink(linkDir, targetDir);
        try
        {
            var check = LocalModelFile.Check(Path.Combine(linkDir, "site.nwd"));
            Assert.False(check.Ok);
            Assert.Equal("INVALID_ARGUMENT", check.Code);
            Assert.Contains("symbolic link", check.Message);
        }
        finally
        {
            Directory.Delete(linkDir);
        }
    }

    [Fact]
    public void File_symlink_and_dangling_file_symlink_are_rejected_with_invalid_argument()
    {
        var fileLink = Path.Combine(_dir, "link-to-model.nwd");
        File.CreateSymbolicLink(fileLink, _file);
        var danglingLink = Path.Combine(_dir, "dangling.nwd");
        File.CreateSymbolicLink(danglingLink, Path.Combine(_dir, "nonexistent-target.nwd"));
        try
        {
            var live = LocalModelFile.Check(fileLink);
            Assert.False(live.Ok);
            Assert.Equal("INVALID_ARGUMENT", live.Code);
            Assert.Contains("symbolic link", live.Message);

            // Must fail with INVALID_ARGUMENT (reparse check), not FILE_NOT_FOUND.
            var dangling = LocalModelFile.Check(danglingLink);
            Assert.False(dangling.Ok);
            Assert.Equal("INVALID_ARGUMENT", dangling.Code);
            Assert.Contains("symbolic link", dangling.Message);
        }
        finally
        {
            File.Delete(fileLink);
            File.Delete(danglingLink);
        }
    }

    [Fact]
    public void Cloud_placeholder_reparse_tags_are_recognized_narrowly()
    {
        Assert.True(LocalModelFile.IsCloudPlaceholderReparseTag(0x9000001Au));
        Assert.True(LocalModelFile.IsCloudPlaceholderReparseTag(0x9000101Au));
        Assert.True(LocalModelFile.IsCloudPlaceholderReparseTag(0x9000F01Au));
        Assert.False(LocalModelFile.IsCloudPlaceholderReparseTag(0xA000000Cu)); // symlink
        Assert.False(LocalModelFile.IsCloudPlaceholderReparseTag(0xA0000003u)); // mount point / junction
        Assert.False(LocalModelFile.IsCloudPlaceholderReparseTag(0x90000018u)); // WCI, not cloud placeholder
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}

/// <summary>
/// Unit tests for <see cref="ErrorSanitizer"/> redaction accuracy, <see cref="ResponseBudget"/> SPILL_FAILED
/// sanitization, and <see cref="ResponseSpillWriter"/> symlink/junction refusal.
/// </summary>
public sealed class ErrorSanitizerAndSpillHardeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-sec-spill-" + Guid.NewGuid().ToString("N"));

    public ErrorSanitizerAndSpillHardeningTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void ErrorSanitizer_masks_paths_and_secrets_without_mangling_exception_names()
    {
        var raw = "InvalidOperationException at \"C:\\Users\\alice\\My Models\\site.nwd\"\n"
            + "and \"\\\\fileserver\\BIM Share\\Tower A\\a.nwd\" and /Users/alice/secret.nwd; "
            + "Bearer abc123DEF456 sk-abcdefghij123456 api_key=mysecret password=hunter2";

        var sanitized = ErrorSanitizer.Sanitize(raw);

        Assert.DoesNotContain("\n", sanitized);
        Assert.DoesNotContain("\r", sanitized);
        Assert.Contains("InvalidOperationException", sanitized);
        Assert.DoesNotContain("alice", sanitized);
        Assert.DoesNotContain("fileserver", sanitized);
        Assert.DoesNotContain("Tower A", sanitized);
        Assert.DoesNotContain("abc123DEF456", sanitized);
        Assert.DoesNotContain("sk-abcdefghij123456", sanitized);
        Assert.DoesNotContain("mysecret", sanitized);
        Assert.DoesNotContain("hunter2", sanitized);
        Assert.Contains("<path>", sanitized);
        Assert.Contains("***", sanitized);
    }

    [Fact]
    public void ResponseBudget_spill_failure_sanitizes_local_paths()
    {
        var blocked = Path.Combine(_dir, "not-a-directory");
        File.WriteAllText(blocked, "x");
        var budget = new ResponseBudget(
            new ResponseSpillWriter(blocked),
            new Dictionary<string, bool>(StringComparer.Ordinal) { ["nwd_get_model_tree"] = false });
        var result = new CallToolResult
        {
            Content = new List<ContentBlock> { new TextContentBlock { Text = """{"ok":true,"roots":[]}""" } }
        };
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"output":"file"}""");

        budget.Apply("nwd_get_model_tree", args, result);

        var body = JObject.Parse(((TextContentBlock)result.Content[0]).Text!);
        Assert.Equal("SPILL_FAILED", (string?)body["error"]?["code"]);
        var message = (string?)body["error"]?["message"] ?? "";
        Assert.DoesNotContain(_dir, message);
    }

    [Fact]
    public void ResponseSpillWriter_refuses_linked_directory_on_write_and_cleanup()
    {
        var target = Path.Combine(_dir, "target");
        Directory.CreateDirectory(target);
        var link = Path.Combine(_dir, "spill-link");
        Directory.CreateSymbolicLink(link, target);
        try
        {
            var writer = new ResponseSpillWriter(link);
            Assert.Throws<IOException>(() => writer.Write("nwd_get_model_tree", new JObject { ["ok"] = true }, ResponseSpillFormat.Json));
            Assert.Empty(Directory.GetFiles(target));

            var oldFile = Path.Combine(target, "old.json");
            File.WriteAllText(oldFile, "{}");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-5));
            Assert.Throws<IOException>(() => writer.Cleanup(DateTime.UtcNow));
            Assert.True(File.Exists(oldFile));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void ResponseSpillWriter_default_directory_matches_localappdata_convention()
    {
        var root = Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } envRoot
            ? envRoot
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(root, "Bimwright", "nwd-mcp", "spill"), ResponseSpillWriter.DefaultDirectory);
    }

    // BW-REDACT-001 FC-RED-01 / FC-RED-02: wire errors mask forward-slash/single-quoted paths and standalone/quoted model filenames.
    [Theory]
    [InlineData("Cannot append Tower East.nwc to current scene.", "Tower East", "<model_file>")]
    [InlineData("Model 'Site Coordination.nwd' is locked.", "Site Coordination", "<model_file>")]
    [InlineData("Failed to read D:/Projects/Client Acme/Campus.nwf from disk.", "Client Acme", "<path>")]
    [InlineData(@"Access to '\\fileserver\Shared Folder\Client Acme\Tower.nwd' is denied.", "Shared Folder", "<path>")]
    public void ErrorSanitizer_masks_model_filenames_and_spaced_paths(string raw, string forbidden, string expectedMarker)
    {
        var sanitized = ErrorSanitizer.Sanitize(raw);

        Assert.DoesNotContain(forbidden, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expectedMarker, sanitized);
    }

    [Fact]
    public void ErrorSanitizer_keeps_text_after_single_quoted_path()
    {
        var sanitized = ErrorSanitizer.Sanitize(@"'C:\Jobs\O'Brien\Tower.nwd' is in use.");
        Assert.Equal("'<path>' is in use.", sanitized);
    }

    // BW-REDACT-001 FC-RED-03 / FC-RED-04: bare Navisworks extensions survive both wire and ToolBaker redaction.
    [Theory]
    [InlineData("Open a model file (.nwd, .nwf, .nwc).")]
    [InlineData("Expected a .nwd, '.nwf', or `.nwc` file, or *.nwd.")]
    [InlineData(@"{""error"":""Expected a .nwd""}")]
    public void Redaction_preserves_bare_navisworks_extensions(string message)
    {
        Assert.Equal(message, ErrorSanitizer.Sanitize(message));
        Assert.Equal(message, BakeRedactor.RedactIssueText(message));
    }

    [Fact]
    public void ErrorSanitizer_keeps_bare_extension_next_to_real_model_filename()
    {
        var sanitized = ErrorSanitizer.Sanitize("No .nwd file named Tower East.nwd; give an .nwc path, not Level 1.nwc.");

        Assert.DoesNotContain("Tower East", sanitized);
        Assert.DoesNotContain("Level 1", sanitized);
        Assert.StartsWith("No .nwd ", sanitized);
        Assert.Contains("; give an .nwc path", sanitized);
        Assert.Contains("<model_file>", sanitized);
    }

    // BW-REDACT-001 FC-RED-05: linear-time redaction on long near-miss input.
    [Fact]
    public void RedactIssueText_large_near_miss_completes_quickly()
    {
        var input = string.Join(" ", Enumerable.Repeat("Model", 25000)) + ".nwx";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var redacted = BakeRedactor.RedactIssueText(input);
        sw.Stop();
        Assert.Equal(input, redacted);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Redaction took {sw.Elapsed.TotalMilliseconds:N0} ms.");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}
