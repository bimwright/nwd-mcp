using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

public sealed class ViewpointToolTests
{
    // T-13a: the plug-in checked IsNullOrEmpty, so a name of spaces saved a viewpoint with a blank name.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task SaveViewpoint_blank_name_is_rejected_without_calling_plugin(string name)
    {
        using var plugin = new FakePlugin();

        var result = JObject.Parse(await new ViewWriteTools(plugin.Client).SaveViewpoint(name, default));

        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Equal("name must not be blank.", (string?)result["error"]?["message"]);
        Assert.Empty(plugin.Received);
    }
}
