using System;
using Bimwright.Nwd.Shared.ToolBaker;

namespace Bimwright.Nwd.Tests;

public sealed class ToolBakerRuntimeTests
{
    [Fact]
    public void DispatchAuthorizerValidatesTargetCommands()
    {
        // allowed domain tools
        Assert.True(BakedToolDispatchAuthorizer.IsAllowed("find_items"));
        Assert.True(BakedToolDispatchAuthorizer.IsAllowed("execute_search_set"));

        // disallowed target commands
        Assert.False(BakedToolDispatchAuthorizer.IsAllowed("send_code"));
        Assert.False(BakedToolDispatchAuthorizer.IsAllowed("batch_execute"));
        Assert.False(BakedToolDispatchAuthorizer.IsAllowed("run_baked_tool"));
        Assert.False(BakedToolDispatchAuthorizer.IsAllowed("unknown_command"));
        Assert.False(BakedToolDispatchAuthorizer.IsAllowed(""));
    }

    [Fact]
    public void CompilerPolicyValidatesForbiddenTokens()
    {
        Assert.True(BakeCompilerPolicy.ValidateSource("var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;").Ok);

        Assert.False(BakeCompilerPolicy.ValidateSource("System.IO.File.Delete(path);").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("System.Diagnostics.Process.Start(info);").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("Environment.GetEnvironmentVariable(\"key\");").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var client = new System.Net.Http.HttpClient();").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("using System.Linq.Expressions;").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var e = Expression.Constant(1);").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("IQueryProvider provider = null;").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var q = Queryable.Where(source, x => true);").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var q = items.AsQueryable();").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var p = ParallelEnumerable.Range(0, 10);").Ok);
        Assert.False(BakeCompilerPolicy.ValidateSource("var p = items.AsParallel();").Ok);
    }

    [Theory]
    [InlineData("valid_tool_1", true)]
    [InlineData("valid_tool\n", false)]
    [InlineData("valid_tool\r\n", false)]
    [InlineData("con", false)]
    [InlineData("prn", false)]
    [InlineData("aux", false)]
    [InlineData("nul", false)]
    [InlineData("com1", false)]
    [InlineData("com9", false)]
    [InlineData("lpt1", false)]
    [InlineData("lpt9", false)]
    public void ToolNameValidationRejectsTrailingNewlineAndDosReservedNames(string name, bool expectedValid)
    {
        Assert.Equal(expectedValid, ToolCompiler.IsValidToolName(name));
        var record = new BakedToolRecord
        {
            Name = name,
            Source = "preset",
            HandlerTool = "find_items",
            SourceCode = "var x = 1;",
            ParamsSchema = "{}",
            FixedArgs = "{}"
        };
        Assert.Equal(expectedValid, ToolCompiler.ValidateRecord(record).Ok);
    }
}
