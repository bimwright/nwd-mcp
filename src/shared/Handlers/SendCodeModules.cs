using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Nwd.Shared.Scripting;
using Bimwright.Nwd.Shared.Security;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Owner decision Q9 (9.1/9.2): the plug-in side of send_code compile-only and Code Modules. Modules and the
/// script are compiled together as one script submission (ipt-mcp's layout): every part starts with
/// <c>#line 1 "module:&lt;name&gt;"</c> or <c>#line 1 "script"</c>, so diagnostics name the part and its line, and
/// leading <c>using</c> directives move to the top (a script accepts them only before code) with their own line mapping.
/// Host-free: Roslyn only, no Navisworks API.
/// </summary>
public static class SendCodeModules
{
    public const string ScriptSource = "script";
    public const string ModulePrefix = "module:";
    private const int MaxDiagnostics = 20;
    private const int MaxSignatures = 200;
    private const int MaxSignatureChars = 512;

    // `using X.Y;`, `using static X.Y;`, `using A = X.Y;`, not `using (...)` or `using var`.
    private static readonly Regex UsingDirective = new(
        @"^\s*using\s+(?:static\s+)?(?:[A-Za-z_]\w*\s*=\s*)?[A-Za-z_][\w.]*(?:<[\w.,\s<>]*>)?\s*;\s*(?://.*)?$",
        RegexOptions.CultureInvariant);

    private static readonly CSharpParseOptions ScriptParse = new(kind: SourceCodeKind.Script);

    /// <summary>The submission: the modules in dependency order, the data prelude when data is given, then the script.</summary>
    public static string Build(IReadOnlyList<ScriptModuleRevision> modules, string script, string? dataJson)
    {
        var head = new StringBuilder();
        var body = new StringBuilder();
        foreach (var module in modules)
            Append(head, body, ModulePrefix + module.Name, module.Code);
        if (dataJson != null)
            body.Append("#line hidden\n").Append(SendCodeTask.DataPrelude).Append('\n');
        Append(head, body, ScriptSource, script);
        return head.ToString() + body;
    }

    private static void Append(StringBuilder head, StringBuilder body, string source, string code)
    {
        var lines = ScriptIdentity.NormalizeSource(code).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (UsingDirective.IsMatch(lines[i]))
            {
                head.Append("#line ").Append(i + 1).Append(" \"").Append(source).Append("\"\n").Append(lines[i].TrimEnd()).Append('\n');
                lines[i] = "";   // blanked in place, so the lines after it keep their numbers
            }
            else if (trimmed.Length != 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }
        }
        body.Append("#line 1 \"").Append(source).Append("\"\n");
        foreach (var line in lines) body.Append(line).Append('\n');
    }

    /// <summary>
    /// rvt-mcp's rule: a module holds declarations only (types and methods). A top-level statement or field would
    /// run in front of every script that loads the module. Null when the module is a valid library.
    /// </summary>
    public static JObject? ShapeError(ScriptModuleRevision module)
    {
        var root = CSharpSyntaxTree.ParseText(module.Code, ScriptParse).GetCompilationUnitRoot();
        foreach (var member in root.Members)
        {
            if (member is GlobalStatementSyntax { Statement: LocalFunctionStatementSyntax }) continue;
            if (member is not (GlobalStatementSyntax or FieldDeclarationSyntax or EventFieldDeclarationSyntax)) continue;
            var position = member.GetLocation().GetLineSpan().StartLinePosition;
            return DiagnosticJson(ModulePrefix + module.Name, position.Line + 1, position.Character + 1, ScriptErrorCodes.CompileFailed,
                "Module source must contain declarations only (types and methods); a top-level statement or field would run before every script that uses it.");
        }
        return null;
    }

    /// <summary>Public and internal declarations of a module as text, like ipt-mcp's signatures (syntax only, nothing runs).</summary>
    public static string[] Signatures(ScriptModuleRevision module)
    {
        var root = CSharpSyntaxTree.ParseText(module.Code, ScriptParse).GetCompilationUnitRoot();
        var signatures = new List<string>();
        foreach (var member in root.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method:
                    signatures.Add(MethodSignature(method.ReturnType, method.Identifier.Text, method.TypeParameterList, method.ParameterList));
                    break;
                case GlobalStatementSyntax { Statement: LocalFunctionStatementSyntax function }:
                    signatures.Add(MethodSignature(function.ReturnType, function.Identifier.Text, function.TypeParameterList, function.ParameterList));
                    break;
                case BaseTypeDeclarationSyntax type:
                    signatures.Add(Keyword(type) + " " + type.Identifier.Text);
                    if (type is TypeDeclarationSyntax typed)
                        foreach (var inner in typed.Members.OfType<MethodDeclarationSyntax>().Where(IsVisible))
                            signatures.Add(type.Identifier.Text + "." + MethodSignature(inner.ReturnType, inner.Identifier.Text, inner.TypeParameterList, inner.ParameterList));
                    break;
                case DelegateDeclarationSyntax @delegate:
                    signatures.Add("delegate " + MethodSignature(@delegate.ReturnType, @delegate.Identifier.Text, @delegate.TypeParameterList, @delegate.ParameterList));
                    break;
            }
        }
        return signatures.Where(s => s.Length <= MaxSignatureChars).Distinct(StringComparer.Ordinal).Take(MaxSignatures).ToArray();
    }

    /// <summary>Compile errors as {source, line, column, code, message, severity}; paths and secrets in messages are masked.</summary>
    public static JArray Diagnostics(IEnumerable<Diagnostic> diagnostics)
        => new(diagnostics.Take(MaxDiagnostics).Select(d =>
        {
            var span = d.Location.GetMappedLineSpan();
            var source = string.IsNullOrEmpty(span.Path) ? ScriptSource : span.Path;
            return (object)DiagnosticJson(source, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, d.Id,
                d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), d.Severity == DiagnosticSeverity.Error ? "error" : "warning");
        }).ToArray());

    public static JObject DiagnosticJson(string source, int line, int column, string code, string message, string severity = "error")
        => new()
        {
            ["source"] = source,
            ["line"] = line,
            ["column"] = column,
            ["code"] = code,
            ["message"] = TextRedactor.Redact(message),
            ["severity"] = severity
        };

    private static bool IsVisible(MethodDeclarationSyntax method)
        => method.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword) || m.IsKind(SyntaxKind.InternalKeyword));

    private static string Keyword(BaseTypeDeclarationSyntax type) => type switch
    {
        TypeDeclarationSyntax t => t.Keyword.Text,
        EnumDeclarationSyntax e => e.EnumKeyword.Text,
        _ => "type"
    };

    private static string MethodSignature(TypeSyntax returnType, string name, TypeParameterListSyntax? typeParameters, ParameterListSyntax parameters)
        => Regex.Replace($"{returnType} {name}{typeParameters}{parameters}", @"\s+", " ");
}
