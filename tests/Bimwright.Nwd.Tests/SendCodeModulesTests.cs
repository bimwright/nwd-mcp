using Bimwright.Nwd.Shared.Handlers;
using Bimwright.Nwd.Shared.Scripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Owner decision Q9 (9.1/9.2): the plug-in's host-free script source with modules, compiled with the same Roslyn
/// scripting path the plug-in uses (no Navisworks): modules and script compile together, diagnostics name their part
/// and line, data still works, and a module that would run code is refused.
/// </summary>
public sealed class SendCodeModulesTests
{
    public sealed class Globals { public string? __data_json; }

    private static Script<object> Create(string source)
        => CSharpScript.Create<object>(source,
            ScriptOptions.Default.WithReferences(typeof(JToken).Assembly).WithImports("System", "System.Linq"), typeof(Globals));

    private static ScriptModuleRevision Module(string name, string code, params string[] requires) => new(name, code, requires);

    [Fact]
    public async Task Q9_modules_compile_with_the_script_in_dependency_order_and_data_still_works()
    {
        var baseModule = Module("base_helper", "using System.Text;\npublic static class BaseHelper { public static string Wrap(string s) => new StringBuilder(s).Append('!').ToString(); }");
        var math = Module("math_helper", "public static class MathHelper { public static int Twice(int n) => n * 2; }", "base_helper");
        var source = SendCodeModules.Build(new[] { baseModule, math }, "BaseHelper.Wrap(MathHelper.Twice((int)data[\"n\"]).ToString())", "{\"n\":21}");

        var script = Create(source);
        Assert.Empty(script.Compile().Where(d => d.Severity == DiagnosticSeverity.Error));
        var state = await script.RunAsync(new Globals { __data_json = "{\"n\":21}" });
        Assert.Equal("42!", state.ReturnValue);
    }

    // Q9 9.1: compile_only diagnostics say which part failed and where, as {source, line, column, code, message, severity}.
    [Fact]
    public void Q9_compile_diagnostics_name_the_module_or_script_and_its_own_line()
    {
        var broken = Module("broken_helper", "// helper\npublic static class Broken\n{\n    public static int One() => missingValue;\n}");
        var source = SendCodeModules.Build(new[] { broken }, "using System.Text;\nvar x = 1;\nundefinedName + x", null);

        var errors = Create(source).Compile().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var diagnostics = SendCodeModules.Diagnostics(errors);

        var module = diagnostics.OfType<JObject>().First(d => (string?)d["source"] == "module:broken_helper");
        Assert.Equal(4, (int?)module["line"]);
        Assert.Equal("CS0103", (string?)module["code"]);
        Assert.Equal("error", (string?)module["severity"]);
        var script = diagnostics.OfType<JObject>().First(d => (string?)d["source"] == "script");
        Assert.Equal(3, (int?)script["line"]);
        Assert.Equal("CS0103", (string?)script["code"]);
        Assert.All(diagnostics, d => Assert.Equal(new[] { "source", "line", "column", "code", "message", "severity" }, ((JObject)d).Properties().Select(p => p.Name)));
    }

    // A leading using directive moves to the top of the submission (a script accepts it only before code) and keeps its own line.
    [Fact]
    public void Q9_a_using_directive_keeps_its_line_after_it_moves_to_the_top()
    {
        var source = SendCodeModules.Build(Array.Empty<ScriptModuleRevision>(), "using System.Text;\n\nnew StringBuilder().Append(missing)", null);

        var error = Assert.Single(SendCodeModules.Diagnostics(Create(source).Compile().Where(d => d.Severity == DiagnosticSeverity.Error)));
        Assert.Equal("script", (string?)error["source"]);
        Assert.Equal(3, (int?)error["line"]);
        Assert.StartsWith("#line 1 \"script\"\nusing System.Text;\n", source, StringComparison.Ordinal);
    }

    // rvt-mcp rule: a module holds declarations only; a statement or field would run before every script that uses it.
    [Theory]
    [InlineData("Console.WriteLine(1);", 1)]
    [InlineData("public static class A { }\nint counter = 0;", 2)]
    [InlineData("public static class A { }\nvar x = 1;", 2)]
    public void Q9_a_module_with_top_level_code_is_refused_with_its_line(string code, int line)
    {
        var error = SendCodeModules.ShapeError(Module("bad_module", code));

        Assert.NotNull(error);
        Assert.Equal("module:bad_module", (string?)error!["source"]);
        Assert.Equal(line, (int?)error["line"]);
        Assert.Equal(ScriptErrorCodes.CompileFailed, (string?)error["code"]);
    }

    [Fact]
    public void Q9_declaration_only_modules_pass_and_list_their_signatures()
    {
        var module = Module("geo_helper",
            "public static class Geo { public static double Area(double w, double h) => w * h; static int Hidden() => 0; }\n" +
            "public enum Axis { X, Y }\n" +
            "int Square(int n) => n * n;\n" +
            "public delegate void Visit(int id);");

        Assert.Null(SendCodeModules.ShapeError(module));
        Assert.Equal(new[] { "class Geo", "Geo.double Area(double w, double h)", "enum Axis", "int Square(int n)", "delegate void Visit(int id)" },
            SendCodeModules.Signatures(module));
    }
}
