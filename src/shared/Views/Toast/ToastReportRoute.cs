#nullable disable
using System;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Views.Toast
{
    /// <summary>
    /// Reads the report id of a successful report_task_result. The toast keeps it on that result's row, and a
    /// click on the row (expanded card only) opens the report; nothing else on the card opens anything.
    /// </summary>
    public static class ToastReportRoute
    {
        public const string ToolName = "report_task_result";

        /// <summary>
        /// The <c>report_id</c> (32 hex digits, as the server names report files) of a successful report_task_result,
        /// read from the command envelope's <c>data</c>; null for anything else.
        /// </summary>
        public static string ReportIdFrom(string toolName, bool success, string resultJson)
        {
            if (!success || !string.Equals(toolName, ToolName, StringComparison.Ordinal) || string.IsNullOrEmpty(resultJson)) return null;
            try
            {
                var root = JToken.Parse(resultJson) as JObject;
                var data = root?["data"] as JObject ?? root;
                var id = (data?["report_id"] as JValue)?.Value as string;
                return id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out _) ? id.ToLowerInvariant() : null;
            }
            catch (Exception) { return null; }
        }
    }
}
