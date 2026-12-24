#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>Runs one clash test. Navisworks updates the results in place: kept clashes stay, gone ones turn resolved.</summary>
public sealed class RunClashTestHandler : INwdCommand
{
    public string Name => "run_clash_test";
    public bool IsReadOnly => false;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);

        var testId = (string?)p["test_id"];
        if (string.IsNullOrWhiteSpace(testId))
            return NwdCommandResult.Fail(System.Guid.Empty, "INVALID_ARGUMENT", "testId must not be blank.", meta);

        var data = ClashHelper.TestsData(doc);
        if (data is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NOT_FOUND", "this document has no Clash Detective data", meta);

        NW.Clash.ClashTest? test;
        try { test = ClashHelper.ResolveTest(data, testId!); }
        catch (System.InvalidOperationException ex)
        { return NwdCommandResult.Fail(System.Guid.Empty, "AMBIGUOUS_ID", ex.Message, meta); }
        if (test is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NOT_FOUND", "no clash test matches test_id; use an id from nwd_list_clash_tests", meta);

        var before = ClashHelper.StatusCounts(test);
        var started = System.DateTime.UtcNow;
        data.TestsRunTest(test);
        var elapsedMs = (long)(System.DateTime.UtcNow - started).TotalMilliseconds;

        // The run replaces the test and disposes the object read before it, so find the test again.
        var after = ClashHelper.ResolveTest(data, testId!)
            ?? throw new System.InvalidOperationException("the test ran, but it can no longer be found by test_id; list the clash tests again");
        return NwdCommandResult.Success(System.Guid.Empty, new JObject
        {
            ["test_id"] = ClashHelper.ItemId(after),
            ["test_name"] = after.DisplayName,
            ["status"] = after.Status.ToString().ToLowerInvariant(),
            ["last_run"] = ClashHelper.Time(after.LastRun),
            ["elapsed_ms"] = elapsedMs,
            ["counts_before"] = before,
            ["counts"] = ClashHelper.StatusCounts(after)
        }, meta);
    }
}
#endif
