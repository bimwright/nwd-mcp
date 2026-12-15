using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Scripting;

/// <summary>
/// Owner decision Q9 (9.1/9.2): send_code compile-only and Code Modules, shared by the gateway and the plug-in.
/// Host-free: no Navisworks API and no compiler. Identity, limits and error codes follow rvt-mcp
/// (<c>ScriptIdentity</c>, <c>ScriptModuleRevision</c>, <c>ScriptLimits</c>, <c>ScriptErrorCodes</c>), so the same
/// module source gets the same revision hash in both gateways.
/// </summary>
public static class ScriptProtocol
{
    /// <summary>
    /// Descriptor capability of a plug-in that reads <c>compile_only</c> and <c>resolved_modules</c> on send_code
    /// (rvt-mcp's name). The gateway never sends either to a plug-in without it: an older plug-in would ignore them,
    /// run the script, or run it without its modules.
    /// </summary>
    public const string Capability = "send_code_v2";

    /// <summary>Wire key of the resolved modules: an array of {name, code, hash, requires} in dependency order.</summary>
    public const string ResolvedModulesKey = "resolved_modules";

    public const string CompileOnlyKey = "compile_only";
}

public static class ScriptLimits
{
    public const int IdentityVersion = 1;
    public const int ModuleBytes = 64 * 1024;
    public const int ModuleCount = 32;
    public const int ResolvedModuleBytes = 256 * 1024;
    public const int DependencyDepth = 16;
}

public static class ScriptErrorCodes
{
    /// <summary>dwg-mcp's code: the plug-in did not confirm compile_only/modules support; nothing was sent.</summary>
    public const string InputsUnsupported = "SCRIPT_INPUTS_UNSUPPORTED";
    public const string InputInvalid = "SCRIPT_INPUT_INVALID";
    public const string CompileFailed = "SCRIPT_COMPILE_FAILED";
    public const string ModuleNotFound = "MODULE_NOT_FOUND";
    public const string ModuleCycle = "MODULE_CYCLE";
    public const string ModuleLimitExceeded = "MODULE_LIMIT_EXCEEDED";
    public const string ModuleConflict = "MODULE_CONFLICT";
    public const string ModuleChanged = "MODULE_CHANGED";
    public const string ModuleInUse = "MODULE_IN_USE";
    public const string ModuleStoreCorrupt = "MODULE_STORE_CORRUPT";
    public const string SourceNotStorable = "SCRIPT_SOURCE_NOT_STORABLE";
}

public sealed class ScriptContractException : ArgumentException
{
    public string ErrorCode { get; }
    public ScriptContractException(string code, string message) : base(message) => ErrorCode = code;
}

public static class ScriptIdentity
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    /// <summary>CRLF and CR become LF, so a module saved from Windows and Unix text has one identity.</summary>
    public static string NormalizeSource(string source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        return source.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    public static int Utf8Bytes(string value) => Utf8.GetByteCount(value);

    public static string CodeSha256(string code) => Sha256(NormalizeSource(code));

    public static string Sha256(string value)
    {
        using (var algorithm = SHA256.Create())
            return string.Concat(algorithm.ComputeHash(Utf8.GetBytes(value)).Select(b => b.ToString("x2")));
    }

    /// <summary>rvt-mcp parity: SHA-256 of the canonical JSON {identity_version, name, code_sha256, requires}.</summary>
    public static string ModuleRevisionHash(string name, string codeSha256, IEnumerable<string> requires)
        => Sha256(Canonical(new JObject
        {
            ["identity_version"] = ScriptLimits.IdentityVersion,
            ["name"] = name,
            ["code_sha256"] = codeSha256,
            ["requires"] = new JArray((requires ?? Enumerable.Empty<string>()).Cast<object>().ToArray())
        }));

    /// <summary>SHA-256 of the canonical JSON array of {name, hash, requires}, in dependency order.</summary>
    public static string ManifestHash(IEnumerable<ScriptModuleRevision> modules)
        => Sha256(Canonical(new JArray((modules ?? Enumerable.Empty<ScriptModuleRevision>()).Select(m => (object)new JObject
        {
            ["name"] = m.Name,
            ["hash"] = m.Hash,
            ["requires"] = new JArray(m.Requires.Cast<object>().ToArray())
        }).ToArray())));

    /// <summary>Keys sorted by ordinal, no whitespace: the canonical form rvt-mcp hashes.</summary>
    private static string Canonical(JToken token) => Sorted(token).ToString(Formatting.None);

    private static JToken Sorted(JToken token) => token switch
    {
        JObject obj => new JObject(obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Sorted(p.Value)))),
        JArray array => new JArray(array.Select(Sorted)),
        _ => token.DeepClone()
    };
}

/// <summary>One saved module source: name, LF-normalized code, direct dependencies and its revision hash.</summary>
public sealed class ScriptModuleRevision
{
    private static readonly Regex NamePattern = new("\\A[a-z][a-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceName = new("\\A(con|prn|aux|nul|com[1-9]|lpt[1-9])\\z", RegexOptions.CultureInvariant);

    public string Name { get; }
    public string Code { get; }
    public string CodeSha256 { get; }
    public string Hash { get; }
    public ReadOnlyCollection<string> Requires { get; }

    public ScriptModuleRevision(string name, string code, IEnumerable<string>? requires = null)
    {
        ValidateName(name);
        if (string.IsNullOrWhiteSpace(code))
            throw new ScriptContractException(ScriptErrorCodes.InputInvalid, "Module source is required.");
        Name = name;
        Code = ScriptIdentity.NormalizeSource(code);
        if (ScriptIdentity.Utf8Bytes(Code) > ScriptLimits.ModuleBytes)
            throw new ScriptContractException(ScriptErrorCodes.ModuleLimitExceeded, $"Module source exceeds {ScriptLimits.ModuleBytes} UTF-8 bytes.");
        Requires = ValidateDependencies(name, requires);
        CodeSha256 = ScriptIdentity.CodeSha256(Code);
        Hash = ScriptIdentity.ModuleRevisionHash(Name, CodeSha256, Requires);
    }

    public static bool IsValidName(string? name)
        => name != null && NamePattern.IsMatch(name) && !DeviceName.IsMatch(name);

    public static void ValidateName(string? name)
    {
        if (!IsValidName(name))
            throw new ScriptContractException(ScriptErrorCodes.InputInvalid,
                "Invalid module name: use 1-64 lowercase letters, digits or underscores, starting with a letter (not a Windows device name).");
    }

    public static ReadOnlyCollection<string> ValidateDependencies(string name, IEnumerable<string>? requires)
    {
        var dependencies = (requires ?? Enumerable.Empty<string>()).ToArray();
        foreach (var dependency in dependencies) ValidateName(dependency);
        if (dependencies.Distinct(StringComparer.Ordinal).Count() != dependencies.Length)
            throw new ScriptContractException(ScriptErrorCodes.InputInvalid, "Duplicate module dependencies are not allowed.");
        if (dependencies.Contains(name, StringComparer.Ordinal))
            throw new ScriptContractException(ScriptErrorCodes.ModuleCycle, "A module cannot depend on itself.");
        if (dependencies.Length > ScriptLimits.ModuleCount)
            throw new ScriptContractException(ScriptErrorCodes.ModuleLimitExceeded, "Too many direct dependencies.");
        return Array.AsReadOnly(dependencies);
    }

    public static bool IsHash(string? hash) => hash != null && Regex.IsMatch(hash, "\\A[a-fA-F0-9]{64}\\z");
}

/// <summary>
/// The modules a send_code request carries: resolved on the gateway, sent with their source, and checked again by
/// the plug-in (the hash is recomputed, so a module that changed on the way is refused with MODULE_CHANGED).
/// </summary>
public static class ScriptModuleWire
{
    public static JArray ToWire(IEnumerable<ScriptModuleRevision> modules)
        => new(modules.Select(m => (object)new JObject
        {
            ["name"] = m.Name,
            ["code"] = m.Code,
            ["hash"] = m.Hash,
            ["requires"] = new JArray(m.Requires.Cast<object>().ToArray())
        }).ToArray());

    /// <summary>Empty when the request carries no modules. Throws <see cref="ScriptContractException"/> on a bad list.</summary>
    public static IReadOnlyList<ScriptModuleRevision> Parse(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null) return Array.Empty<ScriptModuleRevision>();
        if (token is not JArray array)
            throw new ScriptContractException(ScriptErrorCodes.InputInvalid, "resolved_modules must be an array.");
        if (array.Count > ScriptLimits.ModuleCount)
            throw new ScriptContractException(ScriptErrorCodes.ModuleLimitExceeded, $"More than {ScriptLimits.ModuleCount} resolved modules.");
        var modules = new List<ScriptModuleRevision>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var item in array)
        {
            if (item is not JObject obj
                || obj["name"]?.Type != JTokenType.String || obj["code"]?.Type != JTokenType.String || obj["hash"]?.Type != JTokenType.String
                || obj["requires"] is not JArray requires || requires.Any(r => r.Type != JTokenType.String))
                throw new ScriptContractException(ScriptErrorCodes.InputInvalid, "Each resolved module needs name, code, hash and requires.");
            var module = new ScriptModuleRevision((string)obj["name"]!, (string)obj["code"]!, requires.Values<string>().Select(r => r!));
            if (!string.Equals(module.Hash, ((string)obj["hash"]!).ToLowerInvariant(), StringComparison.Ordinal))
                throw new ScriptContractException(ScriptErrorCodes.ModuleChanged, $"Module '{module.Name}' does not match its revision hash.");
            if (names.Contains(module.Name))
                throw new ScriptContractException(ScriptErrorCodes.InputInvalid, $"Module '{module.Name}' is listed twice.");
            // Dependency order: every module comes after the modules it requires.
            if (module.Requires.Any(r => !names.Contains(r)))
                throw new ScriptContractException(ScriptErrorCodes.InputInvalid, $"Module '{module.Name}' comes before a module it requires.");
            names.Add(module.Name);
            bytes += ScriptIdentity.Utf8Bytes(module.Code);
            if (bytes > ScriptLimits.ResolvedModuleBytes)
                throw new ScriptContractException(ScriptErrorCodes.ModuleLimitExceeded, $"Resolved modules exceed {ScriptLimits.ResolvedModuleBytes} UTF-8 bytes.");
            modules.Add(module);
        }
        return modules;
    }
}
