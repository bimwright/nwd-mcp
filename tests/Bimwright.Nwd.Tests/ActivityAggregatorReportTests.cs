using System;
using Bimwright.Nwd.Shared.Views.Toast;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Q11-Toast: the violet Report counter and report rows, no extra idle time for a card that holds a report, and the
/// live status preview the Status window uses for glass opacity. Through the real aggregator with a test clock.
/// </summary>
public sealed class ActivityAggregatorReportTests
{
    private const string ReportId = "0123456789abcdef0123456789abcdef";
    private TimeSpan _now = TimeSpan.Zero;

    private ActivityAggregator Make() => new ActivityAggregator(() => 20, () => _now);

    private void At(double seconds) => _now = TimeSpan.FromSeconds(seconds);

    private static void Ok(ActivityAggregator a, bool image = false) =>
        a.RecordResult("Hide Items", "Hidden 24 items", true, image, true);

    private static void Fail(ActivityAggregator a, bool image = false) =>
        a.RecordResult("Hide Items", "no document", false, image, true);

    private static void Report(ActivityAggregator a) =>
        a.RecordResult("Agent sent a report", "Checked 3 clashes", true, false, true, reportId: ReportId);

    private static ActivitySnapshot Visible(ActivityAggregator a)
    {
        var render = a.TakeRender();
        Assert.Equal(ActivityCardPhase.Visible, render.Phase);
        return render.Card;
    }

    [Fact]
    public void A_report_counts_as_success_and_report_and_each_entry_knows_its_kind()
    {
        var a = Make();
        Ok(a);
        Ok(a, image: true);
        Report(a);
        Fail(a, image: true);

        var card = Visible(a);
        Assert.Equal(3, card.Succeeded);
        Assert.Equal(1, card.Failed);
        Assert.Equal(1, card.Images);
        Assert.Equal(1, card.Reports);
        var entries = card.RecentEntries;
        Assert.False(entries[0].IsCapture || entries[0].IsReport);
        Assert.True(entries[1].IsCapture && !entries[1].IsReport);
        Assert.True(entries[2].IsReport && !entries[2].IsCapture);
        Assert.Equal(ReportId, entries[2].ReportId);                    // its row opens this report
        Assert.Null(entries[0].ReportId);
        Assert.False(entries[3].IsCapture || entries[3].IsReport);      // a failure is never a capture or a report
    }

    [Fact]
    public void A_failed_report_call_is_not_a_report()
    {
        var a = Make();
        a.RecordResult("Agent sent a report", "REPORT_SAVE_FAILED", false, false, true, reportId: ReportId);

        var card = Visible(a);
        Assert.Equal(0, card.Reports);
        Assert.Equal(1, card.Failed);
        Assert.False(card.RecentEntries[0].IsReport);
        Assert.Null(card.RecentEntries[0].ReportId);
    }

    [Fact]
    public void The_nwd_image_path_overload_carries_the_report_id()
    {
        var a = Make();
        a.RecordResult("Agent sent a report", "Checked 3 clashes", true, (string)null, true, reportId: ReportId);

        var card = Visible(a);
        Assert.Equal(1, card.Reports);
        Assert.Equal(0, card.Images);
        Assert.Equal(ReportId, card.RecentEntries[0].ReportId);
    }

    [Fact]
    public void A_card_with_a_report_uses_the_configured_idle_setting_without_extra_time()
    {
        // Q11-Toast: no +30 s hold for a report card.
        var a = Make();
        Ok(a);
        At(10);
        Report(a);
        Visible(a);

        At(29.9);
        Assert.False(a.Tick(true));
        At(30);
        Assert.True(a.Tick(true));
    }

    [Fact]
    public void Later_results_and_pointer_leave_rearm_a_report_card_with_the_normal_idle_setting()
    {
        var a = Make();
        Report(a);
        var id = Visible(a).CardId;

        At(10);
        Ok(a);
        Visible(a);
        At(29.9);
        Assert.False(a.Tick(true));

        a.PointerEntered(id);
        At(40);
        a.PointerLeft(id);
        At(59.9);
        Assert.False(a.Tick(true));
        At(60);
        Assert.True(a.Tick(true));
    }

    [Fact]
    public void A_new_card_starts_without_a_report()
    {
        var a = Make();
        Report(a);
        var first = Visible(a).CardId;
        a.Dismiss(first);
        a.TakeRender();
        a.CardClosed(first);

        At(100);
        Ok(a);
        var card = Visible(a);
        Assert.NotEqual(first, card.CardId);
        Assert.Equal(0, card.Reports);
        At(120);
        Assert.True(a.Tick(true));
    }

    [Fact]
    public void Visible_card_flags_follow_the_status_and_activity_cards()
    {
        var a = Make();
        Assert.False(a.HasVisibleCard);
        Assert.False(a.IsShowingStatus);

        a.ShowStatus("Glass opacity", "80%", 4);
        Visible(a);
        Assert.True(a.HasVisibleCard);
        Assert.True(a.IsShowingStatus);

        Ok(a);
        Visible(a);
        Assert.True(a.HasVisibleCard);
        Assert.False(a.IsShowingStatus);
    }

    [Fact]
    public void Update_visible_status_keeps_the_card_and_rearms_its_own_duration()
    {
        var a = Make();
        a.ShowStatus("Glass opacity", "80%", 4);
        var id = Visible(a).CardId;

        At(3);
        Assert.True(a.UpdateVisibleStatus("Glass opacity", "76%", 4));
        var card = Visible(a);
        Assert.Equal(id, card.CardId);
        Assert.Equal("76%", card.Body);
        At(6.9);
        Assert.False(a.Tick(true));
        At(7);
        Assert.True(a.Tick(true));
    }

    [Fact]
    public void Update_visible_status_never_overwrites_an_activity_card_and_rearm_keeps_it_open()
    {
        var a = Make();
        Assert.False(a.UpdateVisibleStatus("Glass opacity", "76%", 4));   // nothing visible

        Ok(a);
        var card = Visible(a);
        Assert.False(a.UpdateVisibleStatus("Glass opacity", "76%", 4));
        Assert.Equal("Hide Items", card.Title);

        At(15);
        a.RearmVisible();
        At(34.9);
        Assert.False(a.Tick(true));
        At(35);
        Assert.True(a.Tick(true));
    }
}
