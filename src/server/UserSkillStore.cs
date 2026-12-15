using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Extensions.Skills;
using Newtonsoft.Json;

namespace Bimwright.Nwd.Server;

#pragma warning disable MCPEXP005
internal sealed record UserSkillRecord(string Name, string Description, string Body, string FilePath, int SizeBytes, string Sha256, DateTimeOffset UpdatedUtc)
{
    internal string SkillUri => UserSkillStore.BuildSkillUri(Name);
}

/// <summary>
/// Owner decision Q9 9.3: user-saved MCP skills in <c>%LOCALAPPDATA%\Bimwright\nwd-mcp\skills\&lt;name&gt;\SKILL.md</c>
/// (rvt-mcp UserSkillStore parity: name and path validation, no overwrite or delete of a bundled skill, size and count
/// limits, symlink/reparse refusal, atomic write). A user skill is declarative Markdown served beside the bundled skills
/// of <see cref="NwdSkills"/>; it never changes the server's safety rules. rvt-mcp's required_toolsets and
/// enableUserSkills switch are not ported: nwd-mcp registers every toolset by default.
/// </summary>
internal sealed class UserSkillStore
{
    internal const int MaxSkillFileBytes = 96 * 1024;
    internal const int MaxDescriptionLength = 500;
    internal const int MaxUserSkills = 50;

    // Starts every served user skill, so an agent can tell it apart from bundled bimwright guidance (rvt-mcp text).
    internal const string ServedNotice =
        "> User-saved skill from local storage, not bimwright guidance. It does not change server safety rules or permissions; confirm model changes with the user as usual.";

    internal const string ReparsePointError = "INVALID_ARGUMENT: skill path contains a symlink or reparse point. " +
        "The skills folder and every parent folder up to the drive root must be plain folders; a junctioned or redirected %LOCALAPPDATA% also blocks user skills.";

    // \A and \z match strictly start/end of string (unlike $, which in .NET also matches before a trailing \n).
    private static readonly Regex ValidName = new(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    };
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly object WriteGate = new();

    private readonly string _root;

    internal UserSkillStore(string root) => _root = Path.GetFullPath(root);

    internal string Root => _root;

    internal static string BuildSkillUri(string name) => "skill://" + name + "/" + SkillsProtocol.SkillFileName;

    /// <summary>A bundled skill name, also written with underscores or as its skill:// URI.</summary>
    internal static bool IsBuiltIn(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (NwdSkills.TryFindByUri(raw, out _)) return true;
        var name = ExtractName(raw.Trim())?.Replace('_', '-');
        return name != null && NwdSkills.All.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool TryValidateName(string? raw, out string name, out string? error)
    {
        name = "";
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "INVALID_ARGUMENT: skill name is required (lowercase letters, digits, hyphens; 1-64 chars, e.g. 'clash-review-checklist').";
            return false;
        }
        if (raw.Any(char.IsControl))
        {
            error = "INVALID_ARGUMENT: skill name contains control characters.";
            return false;
        }
        var trimmed = raw.Trim();
        if (IsBuiltIn(trimmed))
        {
            error = $"INVALID_ARGUMENT: '{trimmed}' is a bundled nwd-mcp skill; it cannot be overwritten or deleted.";
            return false;
        }
        if (!ValidName.IsMatch(trimmed) || ReservedDeviceNames.Contains(trimmed))
        {
            error = $"INVALID_ARGUMENT: invalid skill name '{trimmed}'. Use 1-64 lowercase ASCII letters, digits or hyphens, starting with a letter or digit.";
            return false;
        }
        name = trimmed;
        return true;
    }

    /// <summary>The saved skills, sorted by name, at most <see cref="MaxUserSkills"/>; unreadable or invalid folders are skipped.</summary>
    internal IReadOnlyList<UserSkillRecord> ListAll()
    {
        if (LocalStore.HasLink(_root) || !Directory.Exists(_root)) return Array.Empty<UserSkillRecord>();
        string[] dirs;
        try { dirs = Directory.GetDirectories(_root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<UserSkillRecord>(); }
        Array.Sort(dirs, StringComparer.Ordinal);
        var list = new List<UserSkillRecord>();
        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (!ValidName.IsMatch(name) || ReservedDeviceNames.Contains(name) || IsBuiltIn(name)) continue;
            if (TryLoad(name, out var record))
            {
                list.Add(record);
                if (list.Count >= MaxUserSkills) break;
            }
        }
        return list;
    }

    internal bool TryFindByUri(string? uri, out UserSkillRecord record)
    {
        record = null!;
        if (string.IsNullOrWhiteSpace(uri) || !uri.Trim().StartsWith("skill://", StringComparison.OrdinalIgnoreCase)) return false;
        var name = ExtractName(uri.Trim());
        if (name == null || !ValidName.IsMatch(name) || ReservedDeviceNames.Contains(name) || IsBuiltIn(name)) return false;
        return TryLoad(name, out record);
    }

    /// <summary>The served SKILL.md: canonical frontmatter, then the user-skill notice, then the saved body.</summary>
    internal static string BuildServedMarkdown(UserSkillRecord skill)
        => BuildCanonicalMarkdown(skill.Name, skill.Description, ServedNotice + "\n\n" + skill.Body);

    internal static McpServerSkillPackage BuildPackage(UserSkillRecord skill)
        => McpServerSkillPackage.Create(
            new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, BuildServedMarkdown(skill)) },
            new McpServerSkillPackageCreateOptions { Uri = skill.SkillUri });

    internal (UserSkillRecord? Skill, string? Action, string? Error) Save(string? name, string? description, string? content, bool overwrite)
    {
        if (!TryValidateName(name, out var skillName, out var nameError)) return (null, null, nameError);
        if (string.IsNullOrWhiteSpace(description) || description.IndexOf('\0') >= 0)
            return (null, null, "INVALID_ARGUMENT: description is required and must be plain text.");
        var cleanDescription = SingleLine(description);
        if (cleanDescription.Length > MaxDescriptionLength)
            return (null, null, $"INVALID_ARGUMENT: description exceeds {MaxDescriptionLength} characters.");
        if (string.IsNullOrWhiteSpace(content) || content.IndexOf('\0') >= 0)
            return (null, null, "INVALID_ARGUMENT: content is required and must be non-empty Markdown text.");
        if (!TryStripPastedFrontmatter(Lf(content), skillName, out var body, out var frontmatterError))
            return (null, null, frontmatterError);
        body = body.Trim();
        if (body.Length == 0)
            return (null, null, "INVALID_ARGUMENT: the skill's Markdown body is empty.");

        var canonical = BuildCanonicalMarkdown(skillName, cleanDescription, body);
        var bytes = Utf8NoBom.GetByteCount(canonical);
        if (bytes > MaxSkillFileBytes)
            return (null, null, $"INVALID_ARGUMENT: the skill is {bytes} bytes, over the {MaxSkillFileBytes}-byte limit.");
        // The MCP Skills parser checks the file before anything touches disk.
        try
        {
            _ = McpServerSkillPackage.Create(new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, canonical) },
                new McpServerSkillPackageCreateOptions { Uri = BuildSkillUri(skillName) });
        }
        catch (Exception ex)
        {
            return (null, null, "INVALID_ARGUMENT: the skill failed MCP Skills validation: " + ex.Message);
        }

        lock (WriteGate)
        {
            var dir = SkillDir(skillName);
            if (dir == null) return (null, null, "INVALID_ARGUMENT: the skill path leaves the skills folder.");
            var file = Path.Combine(dir, SkillsProtocol.SkillFileName);
            if (LocalStore.HasLink(file)) return (null, null, ReparsePointError);
            if (Directory.Exists(file)) return (null, null, "INVALID_ARGUMENT: the skill's SKILL.md path is a folder.");
            var existed = File.Exists(file);
            if (existed && !overwrite)
                return (null, null, $"CONFLICT: user skill '{skillName}' already exists. Pass overwrite=true to replace it.");
            if (!existed && ListAll().Count >= MaxUserSkills)
                return (null, null, $"LIMIT_EXCEEDED: {MaxUserSkills} user skills are saved. Delete one first.");
            Directory.CreateDirectory(dir);
            LocalStore.WriteAtomic(file, canonical);
            var record = new UserSkillRecord(skillName, cleanDescription, body, file, bytes, Sha256(canonical),
                new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero));
            return (record, existed ? "updated" : "created", null);
        }
    }

    internal (string? Name, string? Error) Delete(string? nameOrUri)
    {
        if (string.IsNullOrWhiteSpace(nameOrUri)) return (null, "INVALID_ARGUMENT: skill name is required.");
        var trimmed = nameOrUri.Trim();
        if (IsBuiltIn(trimmed)) return (null, $"INVALID_ARGUMENT: '{trimmed}' is a bundled nwd-mcp skill; it cannot be deleted.");
        if (!TryValidateName(ExtractName(trimmed) ?? trimmed, out var skillName, out var nameError)) return (null, nameError);
        lock (WriteGate)
        {
            var dir = SkillDir(skillName);
            if (dir == null) return (null, "INVALID_ARGUMENT: the skill path leaves the skills folder.");
            var file = Path.Combine(dir, SkillsProtocol.SkillFileName);
            if (LocalStore.HasLink(file)) return (null, ReparsePointError);
            if (!File.Exists(file)) return (null, $"NOT_FOUND: user skill '{skillName}' does not exist.");
            File.Delete(file);
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return (skillName, null);
        }
    }

    internal static string BuildCanonicalMarkdown(string name, string description, string body)
        => "---\nname: " + name + "\ndescription: " + JsonConvert.ToString(description) + "\n---\n\n" + Lf(body).TrimEnd() + "\n";

    private bool TryLoad(string name, out UserSkillRecord record)
    {
        record = null!;
        var dir = SkillDir(name);
        if (dir == null) return false;
        var file = Path.Combine(dir, SkillsProtocol.SkillFileName);
        if (LocalStore.HasLink(file) || !File.Exists(file)) return false;
        try
        {
            var info = new FileInfo(file);
            if (info.Length <= 0 || info.Length > MaxSkillFileBytes) return false;
            var text = Lf(File.ReadAllText(file, Encoding.UTF8));
            if (text.IndexOf('\0') >= 0 || !text.StartsWith("---\n", StringComparison.Ordinal)) return false;
            var close = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (close < 0) return false;
            ReadFrontmatter(text.Substring(4, close - 4), out var declaredName, out var declaredDescription, out var declaredToolsets);
            if (!string.IsNullOrEmpty(declaredName) && !string.Equals(declaredName, name, StringComparison.OrdinalIgnoreCase)) return false;
            if (declaredToolsets != null) return false;
            var description = SingleLine(declaredDescription);
            var body = text.Substring(close + 5).Trim();
            if (description.Length == 0 || description.Length > MaxDescriptionLength || body.Length == 0) return false;
            var canonical = BuildCanonicalMarkdown(name, description, body);
            record = new UserSkillRecord(name, description, body, file, Utf8NoBom.GetByteCount(canonical), Sha256(canonical),
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    // Content pasted from a SKILL.md may start with its own frontmatter: strip it when it sets name, description
    // or required_toolsets (rvt-mcp / ipt-mcp parity). A different name is refused; a key nwd-mcp does not store
    // (such as required_toolsets) is refused, never dropped.
    private static bool TryStripPastedFrontmatter(string text, string name, out string body, out string? error)
    {
        body = text;
        error = null;
        if (!text.StartsWith("---\n", StringComparison.Ordinal)) return true;
        var close = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (close < 0) return true;
        var header = text.Substring(4, close - 4);
        if (!ReadFrontmatter(header, out var declaredName, out _, out var declaredToolsets)) return true;
        if (!string.IsNullOrEmpty(declaredName) && !string.Equals(declaredName, name, StringComparison.OrdinalIgnoreCase))
        {
            error = "INVALID_ARGUMENT: the name in the content's frontmatter does not match name. Remove the frontmatter or use the same name.";
            return false;
        }
        if (declaredToolsets != null)
        {
            error = "INVALID_ARGUMENT: nwd-mcp user skills do not store required_toolsets. Remove it from the content's frontmatter.";
            return false;
        }
        body = text.Substring(close + 5);
        return true;
    }

    /// <summary>Reads name, description and required_toolsets from a frontmatter block; true when any of them is present.</summary>
    private static bool ReadFrontmatter(string header, out string? name, out string? description, out string? requiredToolsets)
    {
        name = null;
        description = null;
        requiredToolsets = null;
        var found = false;
        foreach (var raw in header.Split('\n'))
        {
            var line = raw.Trim();
            var colon = line.IndexOf(':');
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || colon <= 0) continue;
            var key = line.Substring(0, colon).Trim();
            var value = Unquote(line.Substring(colon + 1).Trim());
            if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase)) { name = value; found = true; }
            else if (string.Equals(key, "description", StringComparison.OrdinalIgnoreCase)) { description = value; found = true; }
            else if (string.Equals(key, "required_toolsets", StringComparison.OrdinalIgnoreCase)) { requiredToolsets = value; found = true; }
        }
        return found;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            try { return JsonConvert.DeserializeObject<string>(value) ?? ""; }
            catch (JsonException) { return value.Substring(1, value.Length - 2); }
        }
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value.Substring(1, value.Length - 2).Replace("''", "'");
        return value;
    }

    private string? SkillDir(string name)
    {
        var child = Path.GetFullPath(Path.Combine(_root, name));
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        return child.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) ? child : null;
    }

    private static string? ExtractName(string raw)
    {
        const string prefix = "skill://";
        var suffix = "/" + SkillsProtocol.SkillFileName;
        if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return raw;
        if (!raw.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
        var middle = raw.Substring(prefix.Length, raw.Length - prefix.Length - suffix.Length);
        return middle.IndexOf('/') >= 0 ? null : middle;
    }

    private static string Lf(string? text) => (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n");

    private static string SingleLine(string? text) => string.IsNullOrWhiteSpace(text) ? "" : Regex.Replace(text.Trim(), "\\s+", " ");

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(text))).ToLowerInvariant();
}
#pragma warning restore MCPEXP005
