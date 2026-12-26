using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Handlers;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>Clash Detective tools: argument rules (shared with the plug-in) and calls the server refuses before sending.</summary>
public sealed class ClashToolTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Theory]
    [InlineData("new", "new")]
    [InlineData(" Reviewed ", "reviewed")]
    [InlineData("RESOLVED", "resolved")]
    [InlineData("closed", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void CanonicalStatusAcceptsTheFiveNavisworksStatusesInAnyCase(string? input, string? expected)
        => Assert.Equal(expected, ClashArguments.CanonicalStatus(input));

    [Fact]
    public void ResultStatusesFollowNavisworksOrder()
        => Assert.Equal(new[] { "new", "active", "reviewed", "approved", "resolved" }, ClashArguments.ResultStatuses);

    [Theory]
    [InlineData("T", 100, 0, null)]
    [InlineData("T", 1000, 5, null)]
    [InlineData(" ", 100, 0, "testId must not be blank.")]
    [InlineData("T", 0, 0, "maxItems must be between 1 and 1000.")]
    [InlineData("T", 1001, 0, "maxItems must be between 1 and 1000.")]
    [InlineData("T", 100, -1, "offset must not be negative.")]
    public void ResultsQueryChecksTestIdPageSizeAndOffset(string testId, int maxItems, int offset, string? expected)
        => Assert.Equal(expected, ClashArguments.ValidateResultsQuery(testId, null, maxItems, offset));

    [Fact]
    public void ResultsQueryRefusesAnUnknownStatus()
        => Assert.StartsWith("statuses must contain only:",
            ClashArguments.ValidateResultsQuery("T", new[] { "new", "open" }, 100, 0));

    [Fact]
    public void UpdateNeedsAtLeastOneField()
        => Assert.Equal("Give at least one of status, assignedTo or comment.",
            ClashArguments.ValidateUpdate("T", new[] { "Clash1" }, null, null, null));

    [Fact]
    public void UpdateAcceptsEmptyAssigneeToClearIt()
        => Assert.Null(ClashArguments.ValidateUpdate("T", new[] { "Clash1" }, null, "", null));

    [Fact]
    public void UpdateRefusesBlankComment()
        => Assert.Equal("comment must not be blank.",
            ClashArguments.ValidateUpdate("T", new[] { "Clash1" }, null, null, "  "));

    [Fact]
    public void UpdateRefusesUnknownStatus()
        => Assert.StartsWith("status must be one of:",
            ClashArguments.ValidateUpdate("T", new[] { "Clash1" }, "fixed", null, null));

    [Fact]
    public void UpdateRefusesMissingBlankOrTooManyIds()
    {
        Assert.Equal("resultIds must list at least one result id.",
            ClashArguments.ValidateUpdate("T", Array.Empty<string>(), "new", null, null));
        Assert.Equal("resultIds must not contain blank ids.",
            ClashArguments.ValidateUpdate("T", new[] { "Clash1", " " }, "new", null, null));
        var many = Enumerable.Range(0, ClashArguments.MaxUpdateIds + 1).Select(i => "Clash" + i).ToArray();
        Assert.Equal($"resultIds lists more than {ClashArguments.MaxUpdateIds} ids; split the update.",
            ClashArguments.ValidateUpdate("T", many, "new", null, null));
    }

    [Fact]
    public void UpdateRefusesTextOverTheLimit()
        => Assert.Equal($"comment is longer than {ClashArguments.MaxTextLength} characters.",
            ClashArguments.ValidateUpdate("T", new[] { "Clash1" }, null, null, new string('x', ClashArguments.MaxTextLength + 1)));

    // The two forms Navisworks gives a property value in: "Int32:41036587" and plain text.
    [Theory]
    [InlineData("Int32:41036587", 41036587L)]
    [InlineData("Int64:5000000001", 5000000001L)]
    [InlineData(" 1801481 ", 1801481L)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("None:", null)]
    [InlineData("4,103", null)]
    public void ElementIdIsReadFromThePropertyText(string? text, long? expected)
        => Assert.Equal(expected, ClashItemText.ElementId(text));

    [Theory]
    [InlineData("STR-Tower (1).rvt : 18 : location Shared site", "STR-Tower (1).rvt")]
    [InlineData("STR-Tower.rvt", "STR-Tower.rvt")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LinkFileIsTheFirstPartOfTheLinkName(string? name, string? expected)
        => Assert.Equal(expected, ClashItemText.LinkFile(name));

    // Navisworks matches old results by their description on the next run: an edited one comes back as a new clash
    // and the old one, with its approval, turns resolved. Checked in Navisworks 2025.
    [Fact]
    public void UpdateDoesNotOfferTheDescription()
        => Assert.DoesNotContain(typeof(ClashWriteTools).GetMethod(nameof(ClashWriteTools.UpdateClashResults))!.GetParameters(),
            p => p.Name == "description");

    private const string BadTolerance = "toleranceMm must be a number from 0 to 10000.";

    [Theory]
    [InlineData("Pipes x Beams", "path:/MEP/Pipes", "0:2", null, null, null)]
    [InlineData("Pipes x Beams", "Pipes|Ducts", "0:2|0:3:1", "HardConservative", 0d, null)]
    [InlineData("Gap", "Pipes", "Beams", "clearance", 50d, null)]
    [InlineData(" ", "Pipes", "Beams", null, null, "name must not be blank.")]
    [InlineData("T", "", "Beams", null, null, "selectionA must list at least one set or item id.")]
    [InlineData("T", "Pipes", "Beams| ", null, null, "selectionB must not contain blank entries.")]
    [InlineData("T", "Pipes|0:2", "Beams", null, null, "selectionA mixes saved sets and item ids; use one kind per side.")]
    [InlineData("T", "Pipes", "Beams", "custom", null, "type must be one of: hard, hardconservative, clearance, duplicate.")]
    [InlineData("T", "Pipes", "Beams", "hard", -1d, BadTolerance)]
    [InlineData("T", "Pipes", "Beams", "hard", double.NaN, BadTolerance)]
    [InlineData("T", "Pipes", "Beams", "hard", 10001d, BadTolerance)]
    [InlineData("T", "Pipes", "Beams", "clearance", null, "A clearance test needs toleranceMm above 0: the gap to keep between the two sides.")]
    [InlineData("T", "Pipes", "Beams", "clearance", 0d, "A clearance test needs toleranceMm above 0: the gap to keep between the two sides.")]
    public void CreateChecksNameSelectionsTypeAndTolerance(string name, string a, string b, string? type, double? tolerance, string? expected)
        => Assert.Equal(expected, ClashArguments.ValidateCreate(name, Entries(a), Entries(b), type, tolerance));

    private static string[] Entries(string list) => list.Length == 0 ? Array.Empty<string>() : list.Split('|');

    private static readonly Dictionary<string, Func<FakePlugin, Task<string>>> Refused = new()
    {
        ["create_clash_test clearance without gap"] = p => new ClashWriteTools(p.Client).CreateClashTest("T", new[] { "Pipes" }, new[] { "Beams" }, "clearance", ct: Ct),
        ["get_clash_results maxItems 0"] = p => new ClashTools(p.Client).GetClashResults("T", null, 0, 0, Ct),
        ["get_clash_results bad status"] = p => new ClashTools(p.Client).GetClashResults("T", new[] { "open" }, 10, 0, Ct),
        ["run_clash_test blank id"] = p => new ClashWriteTools(p.Client).RunClashTest(" ", Ct),
        ["update_clash_results no field"] = p => new ClashWriteTools(p.Client).UpdateClashResults("T", new[] { "Clash1" }, ct: Ct),
        ["update_clash_results bad status"] = p => new ClashWriteTools(p.Client).UpdateClashResults("T", new[] { "Clash1" }, status: "fixed", ct: Ct),
    };

    public static IEnumerable<object[]> RefusedCalls() => Refused.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(RefusedCalls))]
    public async Task InvalidArgumentsAreRefusedWithoutReachingThePlugin(string call)
    {
        using var plugin = new FakePlugin();

        var result = JObject.Parse(await Refused[call](plugin));

        Assert.False((bool?)result["ok"], call);
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Empty(plugin.Received);
    }

    [Fact]
    public async Task GetClashResultsLeavesStatusesOutWhenNoneAreGiven()
    {
        using var plugin = new FakePlugin();

        await new ClashTools(plugin.Client).GetClashResults("T", ct: Ct);

        var env = plugin.Single();
        Assert.Equal("get_clash_results", env.Command);
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"test_id":"T","max_items":100,"offset":0}"""), env.Params));
    }
}
