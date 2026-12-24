#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

public sealed class ListClashTestsHandler : INwdCommand
{
    public string Name => "list_clash_tests";
    public bool IsReadOnly => true;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);

        var data = ClashHelper.TestsData(doc);
        var tests = new JArray();
        if (data != null)
        {
            foreach (var (test, folder) in ClashHelper.AllTests(data))
            {
                var counts = ClashHelper.StatusCounts(test);
                int total = 0;
                foreach (var c in counts) total += (int)c.Value!;
                tests.Add(new JObject
                {
                    ["id"] = SavedItemResolver.Id(test.Guid, folder + "/" + SavedItemResolver.Escape(test.DisplayName)),
                    ["name"] = test.DisplayName,
                    ["folder"] = folder.Length == 0 ? null : folder,
                    ["type"] = test.TestType.ToString().ToLowerInvariant(),
                    ["status"] = test.Status.ToString().ToLowerInvariant(),
                    ["tolerance"] = test.Tolerance,
                    ["last_run"] = ClashHelper.Time(test.LastRun),
                    ["result_count"] = total,
                    ["counts"] = counts
                });
            }
        }

        return NwdCommandResult.Success(System.Guid.Empty, new JObject
        {
            ["units"] = doc.Units.ToString(),
            ["test_count"] = tests.Count,
            ["tests"] = tests
        }, meta);
    }
}
#endif
