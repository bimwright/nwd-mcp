using Bimwright.Nwd.Shared.Views.Toast;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Q11-Toast: the report id a toast row keeps to open the Reports window comes from the command envelope of a
/// successful report_task_result, and only from a well-formed id.
/// </summary>
public sealed class ToastReportRouteTests
{
    private const string Id = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void A_successful_report_envelope_yields_its_report_id()
    {
        var envelope = "{\"id\":\"1\",\"ok\":true,\"data\":{\"report_id\":\"" + Id + "\",\"task_id\":\"clash-review\"},\"error\":null,\"meta\":{\"duration_ms\":3}}";
        Assert.Equal(Id, ToastReportRoute.ReportIdFrom("report_task_result", true, envelope));
    }

    [Fact]
    public void An_upper_case_id_is_returned_in_lower_case_like_the_report_file_names()
        => Assert.Equal(Id, ToastReportRoute.ReportIdFrom("report_task_result", true,
            "{\"ok\":true,\"data\":{\"report_id\":\"" + Id.ToUpperInvariant() + "\"}}"));

    [Fact]
    public void A_bare_data_object_is_read_too()
        => Assert.Equal(Id, ToastReportRoute.ReportIdFrom("report_task_result", true, "{\"report_id\":\"" + Id + "\"}"));

    [Theory]
    [InlineData("report_task_result", false)]      // a failed report call opens nothing
    [InlineData("hide_items", true)]               // another tool, even if its data carries the key
    [InlineData("nwd_report_task_result", true)]   // the plug-in sees the unprefixed wire command
    public void Only_a_successful_report_task_result_yields_an_id(string tool, bool success)
        => Assert.Null(ToastReportRoute.ReportIdFrom(tool, success, "{\"ok\":true,\"data\":{\"report_id\":\"" + Id + "\"}}"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"ok\":true,\"data\":{}}")]
    [InlineData("{\"ok\":true,\"data\":{\"report_id\":42}}")]
    [InlineData("{\"ok\":true,\"data\":{\"report_id\":\"0123456789abcdef\"}}")]
    [InlineData("{\"ok\":true,\"data\":{\"report_id\":\"0123456789abcdef0123456789abcdeg\"}}")]
    [InlineData("{\"ok\":true,\"data\":{\"report_id\":\"..\\\\..\\\\secrets\"}}")]
    [InlineData("{\"ok\":true,\"data\":{\"report_id\":\"01234567-89ab-cdef-0123-456789abcdef\"}}")]
    public void A_missing_or_malformed_id_yields_nothing(string? json)
        => Assert.Null(ToastReportRoute.ReportIdFrom("report_task_result", true, json!));
}
