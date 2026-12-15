using Bimwright.Nwd.Shared.Reports;
using Bimwright.Nwd.Shared.Reports.Model;
using Bimwright.Nwd.Shared.Reports.Presentation;

namespace Bimwright.Nwd.Tests;

/// <summary>A report file the server saved, as the shared Reports window shows it.</summary>
public sealed class NwdReportAdapterTests
{
    private static readonly TimeZoneInfo Plus7 = TimeZoneInfo.CreateCustomTimeZone("synthetic+7", TimeSpan.FromHours(7), "synthetic+7", "synthetic+7");

    private static ReportItem Item(string? body, params ReportCall[] calls) => new(
        "0123456789abcdef0123456789abcdef", "task-1", "failed", "Clash check", body,
        new DateTimeOffset(2026, 12, 10, 8, 2, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 10, 8, 3, 0, TimeSpan.Zero),
        "navisworks-2027-1", calls, CallsTruncated: false);

    [Fact]
    public void Fields_map_and_the_documents_are_the_ones_the_recorded_writes_ran_on()
    {
        var report = NwdReportAdapter.ToAgentReport(Item("## Done",
            new ReportCall("nwd_hide_items", "Plant.nwd", new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero), false),
            new ReportCall("nwd_save_viewpoint", "Plant.nwd", null, false),
            new ReportCall("nwd_import_model", "Site.nwf", null, false),
            new ReportCall("nwd_send_code", null, null, true)), Plus7);

        Assert.Equal("0123456789abcdef0123456789abcdef", report.ReportId);
        Assert.Equal("task-1", report.TaskId);
        Assert.Equal("failed", report.Outcome);
        Assert.Equal("Clash check", report.Summary);
        Assert.Equal("2026-12-10T08:02:00.0000000Z", report.CreatedUtc);
        Assert.Equal("2026-12-10T08:03:00.0000000Z", report.UpdatedUtc);
        Assert.Equal("navisworks-2027-1", report.Source.TargetId);
        Assert.Equal(new[] { "Plant.nwd", "Site.nwf" }, report.Documents.Select(d => d.Title));
        Assert.Equal(new[] { "d1", "d2" }, report.Documents.Select(d => d.Ref));
        Assert.Empty(report.Links);   // nwd-mcp saves no links

        // "Open document" lists the report while either document is active (the plug-in pushes the title).
        Assert.True(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Site.nwf", Title = "Site.nwf" }));
        Assert.False(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Untitled", Title = "Untitled" }));
    }

    [Fact]
    public void Recorded_writes_follow_the_body_as_a_section_in_local_time()
    {
        var report = NwdReportAdapter.ToAgentReport(Item("## Done\n- **Level 2** ducts hidden\n",
            new ReportCall("nwd_hide_items", "Plant_[v2].nwd", new DateTimeOffset(2026, 12, 10, 8, 0, 5, TimeSpan.Zero), false),
            new ReportCall("nwd_send_code", null, null, true)), Plus7);

        Assert.StartsWith("## Done\n- **Level 2** ducts hidden\n\n---\n\n### Recorded writes \\(2\\)\n\n", report.Body);
        Assert.Contains("- `nwd_hide_items` · Plant\\_\\[v2\\].nwd · 15:00:05\n", report.Body);
        Assert.EndsWith("- `nwd_send_code` · *code; may not have changed the document*", report.Body);

        var text = MarkdownLiteParser.Parse(report.Body, ReportParseMode.Stored).ToPlainText();
        Assert.Single(MarkdownLiteParser.Parse(report.Body, ReportParseMode.Stored).Blocks, b => b.Kind == MarkdownBlockKind.Heading && b.Level == 3);
        Assert.Contains("Recorded writes (2)", text);
        Assert.Contains("nwd_hide_items · Plant_[v2].nwd · 15:00:05", text);   // escapes render as the title
        Assert.DoesNotContain("**", text);
    }

    [Fact]
    public void A_report_without_recorded_writes_keeps_its_body_and_names_no_document()
    {
        var report = NwdReportAdapter.ToAgentReport(Item("Checked the model.  \n"), Plus7);
        Assert.Equal("Checked the model.", report.Body);
        Assert.Empty(report.Documents);
        // Tied to no document: never shown as another document's, so "Open document" always lists it.
        Assert.True(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Untitled" }));
        Assert.True(ReportPresentationText.Matches(report, null!));
        Assert.Equal("", NwdReportAdapter.ToAgentReport(Item(null), Plus7).Body);

        var truncated = Item(null) with { CallsTruncated = true };
        var body = NwdReportAdapter.ToAgentReport(truncated, Plus7).Body;
        Assert.Equal("### Recorded writes \\(0\\)\n\n\n*More writes ran than were recorded.*", body);
    }
}
