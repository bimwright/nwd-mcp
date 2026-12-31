using System.Text;
using Bimwright.Nwd.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

public sealed class ResponseSpillWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "nwd-spill-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void JsonSpillWritesFileAndOkEnvelope()
    {
        var writer = new ResponseSpillWriter(_directory);
        var payload = new JObject { ["roots"] = new JArray(new JObject { ["item_id"] = "0:0" }) };

        var spill = writer.Write("nwd_get_model_tree", payload, ResponseSpillFormat.Json);

        Assert.True(File.Exists(spill.Path));
        Assert.EndsWith(".json", spill.Path);
        Assert.True(spill.Envelope.Value<bool>("ok"));
        Assert.Equal("file", spill.Envelope.Value<string>("output_mode"));
        Assert.Equal(spill.Path, spill.Envelope.Value<string>("path"));
    }

    private string Seed(string name, DateTime lastWriteUtc)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    [Fact]
    public void DefaultRetentionKeeps35HourFileAndDeletes37HourFile()
    {
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        var young = Seed("young.json", now.AddHours(-35));
        var old = Seed("old.json", now.AddHours(-37));

        var writer = new ResponseSpillWriter(_directory);
        var cleanup = writer.Cleanup(now);

        Assert.Equal(TimeSpan.FromHours(36), writer.Retention);
        Assert.Equal(1, cleanup.DeletedCount);
        Assert.True(File.Exists(young));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void NoFileCountCapDeletesFilesYoungerThanRetention()
    {
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 120; i++)
            Seed("spill-" + i + ".json", now.AddMinutes(-i * 15)); // newest 0 h, oldest ~29.75 h

        var cleanup = new ResponseSpillWriter(_directory).Cleanup(now);

        Assert.Equal(0, cleanup.DeletedCount);
        Assert.Equal(120, cleanup.RemainingCount);
    }

    [Fact]
    public void CustomRetentionIsHonoured()
    {
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        var kept = Seed("47h.json", now.AddHours(-47));
        var removed = Seed("49h.json", now.AddHours(-49));

        var cleanup = new ResponseSpillWriter(_directory, retentionHours: 48).Cleanup(now);

        Assert.Equal(1, cleanup.DeletedCount);
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(removed));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(24 * 365 + 1)]
    public void OutOfRangeRetentionFallsBackTo36Hours(int hours)
        => Assert.Equal(TimeSpan.FromHours(36), new ResponseSpillWriter(_directory, hours).Retention);

    [Fact]
    public void EveryNewSpillRunsCleanupAndKeepsYoungFiles()
    {
        var now = DateTime.UtcNow;
        for (var i = 0; i < 60; i++)
            Seed("existing-" + i + ".json", now.AddMinutes(-i - 1));
        var expired = Seed("expired.json", now.AddHours(-40));

        var spill = new ResponseSpillWriter(_directory).Write(
            "nwd_get_model_tree",
            new JObject { ["ok"] = true },
            ResponseSpillFormat.Json);

        Assert.True(File.Exists(spill.Path));
        Assert.False(File.Exists(expired));
        Assert.Equal(61, Directory.GetFiles(_directory).Length);
    }

    [Theory]
    [InlineData(ResponseSpillFormat.Text, true)]
    [InlineData(ResponseSpillFormat.Text, false)]
    [InlineData(ResponseSpillFormat.Json, true)]
    [InlineData(ResponseSpillFormat.Json, false)]
    [InlineData(ResponseSpillFormat.Ndjson, true)]
    [InlineData(ResponseSpillFormat.Ndjson, false)]
    [InlineData(ResponseSpillFormat.Sqlite, true)]
    [InlineData(ResponseSpillFormat.Sqlite, false)]
    public void PreviewStaysSmallOnWireAfterEscapingAcrossFormats(ResponseSpillFormat format, bool nonAsciiWithQuotes)
    {
        var line = nonAsciiWithQuotes
            ? "{\"name\":\"\u05D7\u05D3\u05E8 \u05E9\u05D9\u05E0\u05D4\",\"id\":123456,\"note\":\"a \\\"quoted\\\" word\"}\n"
            : "{\"name\":\"Room\",\"id\":1}\n";

        object payload = format == ResponseSpillFormat.Text
            ? string.Concat(Enumerable.Repeat(line, 5000))
            : new JArray(Enumerable.Range(0, 30).Select(i => new JObject
            {
                ["id"] = i,
                ["name"] = nonAsciiWithQuotes ? "\u05D7\u05D3\u05E8 \u05E9\u05D9\u05E0\u05D4" : "Room",
                ["note"] = string.Concat(Enumerable.Repeat(line, 50))
            }));

        var spill = new ResponseSpillWriter(_directory).Write("nwd_get_model_tree", payload, format);

        Assert.True(spill.PreviewTruncated);
        Assert.True(spill.Envelope.Value<bool>("preview_truncated"));
        Assert.True(Encoding.UTF8.GetByteCount(spill.Preview) <= ResponseSpillWriter.PreviewMaxBytes);
        Assert.True(ResponseSpillWriter.WireBytes(spill.Preview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.True(spill.Preview.Length > 1000);
        Assert.DoesNotContain("\uFFFD", spill.Preview);
    }

    [Fact]
    public void PreviewTruncatesWhenRawUtf8FitsButEscapedWireExceedsLimit()
    {
        // 5,000 Hebrew letters = 10,000 UTF-8 bytes (< 16 KiB) but 30,002 escaped wire bytes (> 24 KiB).
        var payload = new string('\u05D0', 5000);
        Assert.True(Encoding.UTF8.GetByteCount(payload) < ResponseSpillWriter.PreviewMaxBytes);
        Assert.True(ResponseSpillWriter.WireBytes(payload) > ResponseSpillWriter.PreviewMaxWireBytes);

        var spill = new ResponseSpillWriter(_directory).Write("nwd_get_model_tree", payload, ResponseSpillFormat.Text);

        Assert.True(spill.PreviewTruncated);
        Assert.True(spill.Envelope.Value<bool>("preview_truncated"));
        Assert.True(Encoding.UTF8.GetByteCount(spill.Preview) <= ResponseSpillWriter.PreviewMaxBytes);
        Assert.True(ResponseSpillWriter.WireBytes(spill.Preview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.True(spill.Preview.Length > 1000);
        Assert.DoesNotContain("\uFFFD", spill.Preview);
        Assert.Equal(payload, File.ReadAllText(spill.Path, Encoding.UTF8));
    }

    [Theory]
    [InlineData("small ascii preview")]
    [InlineData("\u05D7\u05D3\u05E8 \"quoted\" \U0001F525")]
    public void SmallInputIsNotTruncated(string payload)
    {
        var spill = new ResponseSpillWriter(_directory).Write("nwd_get_model_tree", payload, ResponseSpillFormat.Text);

        Assert.False(spill.PreviewTruncated);
        Assert.False(spill.Envelope.Value<bool>("preview_truncated"));
        Assert.Equal(payload, spill.Preview);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("abc")]
    public void FourByteEmojiTruncationProducesNoReplacementCharacter(string prefix)
    {
        var payload = prefix + string.Concat(Enumerable.Repeat("\U0001F525", 5000));

        var preview = ResponseSpillWriter.TakePreview(payload, out var truncated);

        Assert.True(truncated);
        Assert.True(Encoding.UTF8.GetByteCount(preview) <= ResponseSpillWriter.PreviewMaxBytes);
        Assert.True(ResponseSpillWriter.WireBytes(preview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.DoesNotContain("\uFFFD", preview);
        for (var i = 0; i < preview.Length; i++)
        {
            if (char.IsHighSurrogate(preview[i]))
            {
                Assert.True(i + 1 < preview.Length && char.IsLowSurrogate(preview[i + 1]));
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(preview[i]));
            }
        }
    }

    [Fact]
    public void TakePreviewAndWireBytesHandleNullSafely()
    {
        var preview = ResponseSpillWriter.TakePreview(null, out var truncated);

        Assert.Equal(string.Empty, preview);
        Assert.False(truncated);
        Assert.Equal(ResponseSpillWriter.WireBytes(string.Empty), ResponseSpillWriter.WireBytes(null));
        Assert.Equal(2, ResponseSpillWriter.WireBytes(null));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
        }
        catch { }
    }
}
