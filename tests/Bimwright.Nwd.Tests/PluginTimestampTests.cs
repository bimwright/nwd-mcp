using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// T-25d: a "_utc" value came back in local time in the 2026-12-10 test. Newtonsoft's default DateParseHandling turns
// an ISO string into a DateTime while it reads the plug-in reply; one with an offset becomes local time, and writing
// it back changes its text.
public sealed class PluginTimestampTests
{
    [Fact]
    public async Task Date_like_strings_from_the_plugin_are_returned_unchanged()
    {
        var sent = new JObject
        {
            ["saved_utc"] = "2026-12-10T01:02:03.4567890Z",
            ["started_utc"] = "2026-12-10T01:02:03.4567890+00:00", // DateTimeOffset.ToString("o"), as RuntimeIdentity writes it
            ["opened_at"] = "2026-12-10T08:02:03+07:00",
            ["day"] = "2026-12-10",
        };
        using var plugin = new FakePlugin();
        plugin.Reply = env => NwdCommandResult.Success(env.Id, sent, new NwdResponseMeta());

        // Compare the text the agent gets: parsing it again with defaults would hide the change.
        var text = await new QueryTools(plugin.Client).GetDocumentInfo(default);

        foreach (var (key, value) in sent)
            Assert.Contains($"\"{key}\":\"{value}\"", text);
    }
}
