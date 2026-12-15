using Bimwright.Nwd.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// T-25d: RawJson.Parse replaces JToken.Parse where the gateway reads a result to write it back
// (ResponseBudget, ResponseSpillWriter, ToolArgumentGuard, TargetErrorPayload).
public sealed class RawJsonTests
{
    [Fact]
    public void Date_strings_are_written_back_as_read()
    {
        const string text = """{"a":"2026-12-10T01:02:03.4567890+00:00","b":["2026-12-10T01:02:03.4567890Z"]}""";

        Assert.Equal(text, RawJson.Parse(text).ToString(Formatting.None));
    }

    [Theory]
    [InlineData("""{"a":1} x""")]
    [InlineData("""{"a":1} {"b":2}""")]
    [InlineData("""{"a":1""")]
    public void Malformed_or_trailing_content_throws_like_JToken_Parse(string text)
    {
        Assert.ThrowsAny<JsonException>(() => JToken.Parse(text));
        Assert.ThrowsAny<JsonException>(() => RawJson.Parse(text));
    }

    [Fact]
    public void A_trailing_comment_is_allowed_like_JToken_Parse()
        => Assert.Equal(1, (int)RawJson.Parse("""{"a":1} /* note */""")["a"]!);
}
