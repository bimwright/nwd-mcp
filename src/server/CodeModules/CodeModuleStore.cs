using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Scripting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.CodeModules;

/// <summary>A saved module head: the source revision plus what the compile-only check reported.</summary>
internal sealed record CodeModuleRecord(ScriptModuleRevision Revision, string Description, JArray Signatures, JObject CompiledHost, string UpdatedAt);

/// <summary>What one compile-only run on Navisworks confirmed for the module being saved.</summary>
internal sealed record CodeModuleCompilation(int HostYear, string RuntimeIdentity, IReadOnlyList<string> Signatures)
{
    internal JObject Host(string manifestHash) => new()
    {
        ["host_year"] = HostYear, ["runtime_identity"] = RuntimeIdentity, ["compile_verified"] = true,
        ["native_verified"] = false, ["runtime_observed"] = false, ["module_manifest_hash"] = manifestHash
    };
}

/// <summary>Resolved modules in dependency order (every module after the ones it requires) and their manifest hash.</summary>
internal sealed class CodeModuleSnapshot
{
    internal IReadOnlyList<string> Roots { get; }
    internal IReadOnlyList<ScriptModuleRevision> Modules { get; }
    internal string ManifestHash { get; }

    internal CodeModuleSnapshot(IEnumerable<string> roots, IEnumerable<ScriptModuleRevision> modules)
    {
        Roots = roots.ToArray();
        Modules = modules.ToArray();
        ManifestHash = ScriptIdentity.ManifestHash(Modules);
    }
}

/// <summary>
/// Owner decision Q9 9.2: saved send_code helper modules (rvt-mcp CodeModuleStore parity: names, limits, revision hash,
/// dependency resolution, credential refusal, expected_hash). Stored as one JSON file per module in
/// <c>%LOCALAPPDATA%\Bimwright\nwd-mcp\modules\&lt;name&gt;.json</c>, written with the family's atomic file swap under a
/// cross-process lock. Unlike rvt-mcp, expected_hash is optional on save and delete: when given it must match the
/// current head (MODULE_CONFLICT otherwise, nothing changes); when omitted, save creates or replaces and delete removes.
/// rvt-mcp keeps every revision in SQLite; this store keeps the current head only.
/// </summary>
internal sealed class CodeModuleStore
{
    private const int Schema = 1;
    private readonly string _directory;

    internal CodeModuleStore(string directory) => _directory = Path.GetFullPath(directory);

    internal string Directory => _directory;

    /// <summary>Test seam: runs inside the lock, after the expected hash was checked again and before the file is written.</summary>
    internal Action? BeforeWriteForTests { get; set; }

    internal async Task<(CodeModuleRecord Record, bool Changed, CodeModuleSnapshot Snapshot, CodeModuleCompilation Validation)> SaveAsync(
        string name, string code, string? description, IEnumerable<string>? requires, string? expectedHash,
        Func<CodeModuleSnapshot, CancellationToken, Task<CodeModuleCompilation>> compile, CancellationToken cancellation = default)
    {
        var candidate = new ScriptModuleRevision(name, code, requires);
        expectedHash = CheckHash(expectedHash);
        description ??= "";
        if (description.Length > 500 || description.IndexOf('\0') >= 0)
            throw Error(ScriptErrorCodes.InputInvalid, "description must be plain text of at most 500 characters.");
        CheckPersistence(candidate.Code);
        CheckPersistence(description);
        cancellation.ThrowIfCancellationRequested();

        CodeModuleSnapshot snapshot;
        lock (Gate)
        {
            CheckExpected(ReadHead(name), expectedHash);
            snapshot = Resolve(new[] { name }, candidate);
        }
        // No lock spans the compile on Navisworks.
        var validation = await compile(snapshot, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();

        return WithLock(() =>
        {
            var current = ReadHead(name);
            CheckExpected(current, expectedHash);
            foreach (var dependency in snapshot.Modules.Where(m => m.Name != name))
                if (ReadHead(dependency.Name)?.Revision.Hash != dependency.Hash)
                    throw Error(ScriptErrorCodes.ModuleConflict, $"Module '{dependency.Name}' changed during the compile check; nothing was saved.");
            if (current != null && current.Revision.Hash == candidate.Hash && current.Description == description)
                return (current, false, snapshot, validation);
            BeforeWriteForTests?.Invoke();
            var record = new CodeModuleRecord(candidate, description, new JArray(validation.Signatures.Cast<object>().ToArray()),
                validation.Host(snapshot.ManifestHash), DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            System.IO.Directory.CreateDirectory(_directory);
            RefuseLinks(PathOf(name));
            LocalStore.WriteAtomic(PathOf(name), ToJson(record).ToString(Formatting.Indented));
            return (record, true, snapshot, validation);
        });
    }

    /// <summary>The named modules and everything they require, in dependency order.</summary>
    internal CodeModuleSnapshot Resolve(IEnumerable<string>? roots)
    {
        var names = (roots ?? Enumerable.Empty<string>()).ToArray();
        foreach (var name in names) ScriptModuleRevision.ValidateName(name);
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw Error(ScriptErrorCodes.InputInvalid, "A module is named twice in modules.");
        if (names.Length > ScriptLimits.ModuleCount)
            throw Error(ScriptErrorCodes.ModuleLimitExceeded, $"More than {ScriptLimits.ModuleCount} modules.");
        lock (Gate) return Resolve(names, null);
    }

    internal (IReadOnlyList<(CodeModuleRecord Record, string DependencyStatus)> Items, int Total) ReadPage(string? nameFilter, int startIndex, int limit)
    {
        if (startIndex < 0 || limit < 1 || limit > 500)
            throw Error(ScriptErrorCodes.InputInvalid, "start_index must be 0 or more and limit 1-500.");
        lock (Gate)
        {
            var names = Names().Where(n => n.IndexOf(nameFilter ?? "", StringComparison.Ordinal) >= 0).ToArray();
            var items = new List<(CodeModuleRecord, string)>();
            foreach (var name in names.Skip(startIndex).Take(limit))
            {
                if (ReadHead(name) is not { } record) continue;
                var status = "current";
                try
                {
                    if (Resolve(new[] { name }, null).ManifestHash != (string?)record.CompiledHost["module_manifest_hash"]) status = "changed";
                }
                catch (ScriptContractException ex) when (ex.ErrorCode is ScriptErrorCodes.ModuleNotFound or ScriptErrorCodes.ModuleCycle or ScriptErrorCodes.ModuleLimitExceeded)
                {
                    status = ex.ErrorCode == ScriptErrorCodes.ModuleNotFound ? "missing" : ex.ErrorCode == ScriptErrorCodes.ModuleCycle ? "cycle" : "limit_exceeded";
                }
                items.Add((record, status));
            }
            return (items, names.Length);
        }
    }

    /// <summary>Removes the module head. Refuses while another module requires it (no force delete).</summary>
    internal CodeModuleRecord Delete(string name, string? expectedHash)
    {
        ScriptModuleRevision.ValidateName(name);
        expectedHash = CheckHash(expectedHash);
        return WithLock(() =>
        {
            var current = ReadHead(name) ?? throw Error(ScriptErrorCodes.ModuleNotFound, $"Module '{name}' does not exist.");
            CheckExpected(current, expectedHash);
            foreach (var other in Names().Where(n => n != name))
                if (ReadHead(other)!.Revision.Requires.Contains(name, StringComparer.Ordinal))
                    throw Error(ScriptErrorCodes.ModuleInUse, $"Module '{other}' requires '{name}'; delete or change it first.");
            BeforeWriteForTests?.Invoke();
            RefuseLinks(PathOf(name));
            File.Delete(PathOf(name));
            return current;
        });
    }

    // One process can hold several stores on the same folder; the named mutex covers other gateway processes.
    private static readonly object Gate = new();

    private T WithLock<T>(Func<T> action)
    {
        lock (Gate)
            return BoundedLogFile.WithLock(Path.Combine(_directory, ".lock"), action, 5000);
    }

    private CodeModuleSnapshot Resolve(string[] roots, ScriptModuleRevision? candidate)
    {
        var loaded = new Dictionary<string, ScriptModuleRevision>(StringComparer.Ordinal);
        var heights = new Dictionary<string, int>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<ScriptModuleRevision>();
        long bytes = 0;
        void Visit(string name, int depth)
        {
            if (depth > ScriptLimits.DependencyDepth) throw Error(ScriptErrorCodes.ModuleLimitExceeded, "The module dependency graph is too deep.");
            if (active.Contains(name)) throw Error(ScriptErrorCodes.ModuleCycle, "The modules require each other in a cycle.");
            if (heights.TryGetValue(name, out var height))
            {
                if (depth + height - 1 > ScriptLimits.DependencyDepth) throw Error(ScriptErrorCodes.ModuleLimitExceeded, "The module dependency graph is too deep.");
                return;
            }
            var revision = candidate?.Name == name ? candidate : ReadHead(name)?.Revision;
            if (revision == null) throw Error(ScriptErrorCodes.ModuleNotFound, $"Module '{name}' does not exist. List saved modules with nwd_list_code_modules.");
            loaded.Add(name, revision);
            bytes += ScriptIdentity.Utf8Bytes(revision.Code);
            if (loaded.Count > ScriptLimits.ModuleCount || bytes > ScriptLimits.ResolvedModuleBytes)
                throw Error(ScriptErrorCodes.ModuleLimitExceeded,
                    $"The resolved modules exceed {ScriptLimits.ModuleCount} modules or {ScriptLimits.ResolvedModuleBytes} UTF-8 bytes.");
            active.Add(name);
            foreach (var dependency in revision.Requires) Visit(dependency, depth + 1);
            active.Remove(name);
            heights[name] = 1 + revision.Requires.Select(d => heights[d]).DefaultIfEmpty(0).Max();
            order.Add(revision);
        }
        foreach (var root in roots) Visit(root, 1);
        return new CodeModuleSnapshot(roots, order);
    }

    private string PathOf(string name) => Path.Combine(_directory, name + ".json");

    private string[] Names()
    {
        RefuseLinks(_directory);
        if (!System.IO.Directory.Exists(_directory)) return Array.Empty<string>();
        return System.IO.Directory.GetFiles(_directory, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n != null && ScriptModuleRevision.IsValidName(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    private CodeModuleRecord? ReadHead(string name)
    {
        var path = PathOf(name);
        RefuseLinks(path);
        if (!File.Exists(path)) return null;
        try
        {
            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                text = reader.ReadToEnd();
            // Dates stay strings: updated_at is checked as text.
            using var json = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            var obj = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if ((int?)obj["schema"] != Schema || (string?)obj["name"] != name
                || obj["code"]?.Type != JTokenType.String || obj["description"]?.Type != JTokenType.String
                || obj["requires"] is not JArray requires || requires.Any(t => t.Type != JTokenType.String)
                || obj["signatures"] is not JArray signatures || signatures.Any(t => t.Type != JTokenType.String)
                || obj["compiled_host"] is not JObject host || host["compile_verified"]?.Type != JTokenType.Boolean || !(bool)host["compile_verified"]!
                || obj["updated_at"]?.Type != JTokenType.String)
                throw Corrupt(name);
            var revision = new ScriptModuleRevision(name, (string)obj["code"]!, requires.Values<string>().Select(r => r!));
            if (revision.Hash != (string?)obj["hash"] || revision.CodeSha256 != (string?)obj["code_sha256"] || revision.Code != (string)obj["code"]!)
                throw Corrupt(name);
            return new CodeModuleRecord(revision, (string)obj["description"]!, signatures, host, (string)obj["updated_at"]!);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidCastException or FormatException)
        {
            throw Corrupt(name);
        }
    }

    private static JObject ToJson(CodeModuleRecord record) => new()
    {
        ["schema"] = Schema,
        ["name"] = record.Revision.Name,
        ["hash"] = record.Revision.Hash,
        ["description"] = record.Description,
        ["code"] = record.Revision.Code,
        ["code_sha256"] = record.Revision.CodeSha256,
        ["requires"] = new JArray(record.Revision.Requires.Cast<object>().ToArray()),
        ["signatures"] = record.Signatures,
        ["compiled_host"] = record.CompiledHost,
        ["updated_at"] = record.UpdatedAt
    };

    private static void CheckExpected(CodeModuleRecord? current, string? expected)
    {
        if (expected != null && current?.Revision.Hash != expected)
            throw Error(ScriptErrorCodes.ModuleConflict, current == null
                ? "expected_hash was given but the module does not exist; nothing changed."
                : "The module's current hash does not match expected_hash; nothing changed. List it with nwd_list_code_modules and review it first.");
    }

    private static string? CheckHash(string? hash)
    {
        if (hash == null) return null;
        if (!ScriptModuleRevision.IsHash(hash)) throw Error(ScriptErrorCodes.InputInvalid, "expected_hash must be a 64-character hex revision hash.");
        return hash.ToLowerInvariant();
    }

    private static void RefuseLinks(string path)
    {
        if (LocalStore.HasLink(path))
            throw Error(ScriptErrorCodes.ModuleStoreCorrupt,
                "The module folder or a folder above it is a symbolic link, junction or reparse point; module storage refuses it. " +
                "The modules folder and every parent folder up to the drive root must be plain folders.");
    }

    // rvt-mcp CodeModuleStore.CheckPersistence: credential-like source is never stored. Its patterns are rvt-mcp's
    // SecretMasker (keys, bearer tokens, secret JSON fields, key=value secrets) plus a quoted credential assignment.
    private static readonly Regex[] CredentialPatterns =
    {
        new(@"sk-[A-Za-z0-9_\-]{10,}", RegexOptions.CultureInvariant),
        new(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.CultureInvariant),
        new(@"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.CultureInvariant),
        new(@"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----", RegexOptions.CultureInvariant),
        new(@"(?i)bearer\s+[A-Za-z0-9_\-\.=]+", RegexOptions.CultureInvariant),
        new(@"(?i)""(?:authorization|api[_\-]?key|password|auth_token|token|access_token|refresh_token|secret|client_secret)""\s*:\s*""[^""]+""", RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:auth_token|access_token|refresh_token|client_secret|api_key)\b(?::(?!:)[ \t]*|=(?!=))[^\s,&;'""()\[\]{}<>\\]+", RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:password|api_?key|access_?token|client_?secret|authorization)\b\s*=\s*@?""[^""]+""", RegexOptions.CultureInvariant),
    };

    internal static bool LooksLikeCredential(string text)
    {
        var policyText = text.Replace("\\\"", "\"").Replace("\"\"", "\"");
        return CredentialPatterns.Any(p => p.IsMatch(policyText) || p.IsMatch(text));
    }

    private static void CheckPersistence(string text)
    {
        if (LooksLikeCredential(text))
            throw Error(ScriptErrorCodes.SourceNotStorable, "The module source or description contains a credential-like value; pass it at run time in data instead.");
    }

    private static ScriptContractException Error(string code, string message) => new(code, message);

    private static ScriptContractException Corrupt(string name)
        => Error(ScriptErrorCodes.ModuleStoreCorrupt, $"The saved file of module '{name}' failed its integrity check; it was left as is.");
}
