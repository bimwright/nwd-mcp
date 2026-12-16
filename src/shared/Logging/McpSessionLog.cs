#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using Bimwright.Nwd.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Logging
{
    public class McpCallEntry
    {
        public int Index { get; set; }
        public string CallId { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public string ToolName { get; set; } = string.Empty;
        public bool Success { get; set; }
        public long DurationMs { get; set; }
        public string? ParamsJson { get; set; }
        public string? ErrorMessage { get; set; }
        public string? CodeSnippet { get; set; }
        public string? ResultJson { get; set; }
        public string? Summary { get; set; }
        public string? ToolDescription { get; set; }
        public string? ServerDescription { get; set; }
        /// <summary>Exact UTF-8 byte length of the raw input payload before in-memory redaction/truncation.</summary>
        public int? InputBytes { get; set; }
        /// <summary>Exact UTF-8 byte length of the output/error before in-memory truncation (or pre-spill size when spilled).</summary>
        public int? OutputBytes { get; set; }
        /// <summary>ResultJson exceeded the 10 KiB in-memory display cap and was truncated.</summary>
        public bool OutputTruncated { get; set; }
        /// <summary>Oversized output was spilled to a local file rather than returned inline.</summary>
        public bool OutputSpilled { get; set; }
        /// <summary>Trusted local spill path set directly by the host when <see cref="OutputSpilled"/> is true.</summary>
        public string? SpillPath { get; set; }
        public bool? IsReadOnly { get; set; }
        public string? ClientName { get; set; }
        public bool ParamsTruncated { get; set; }
        public bool PreserveSummary { get; set; }

        // Kept cleanly inactive for presentation parity (nwd-mcp is session-only and has no batch_execute).
        public bool IsHistorical { get; set; }
        public string? SessionTag { get; set; }
        public McpCallEntry? BatchParent { get; set; }
        public int BatchChildIndex { get; set; }
        public bool BatchSkipped { get; set; }
        public bool BatchOutcomeUnknown { get; set; }
        public bool IsBatchChild => BatchParent != null;
        public int BatchChildOrder => BatchParent != null ? BatchChildIndex : 0;

        public string TimeLabel => Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public sealed class McpSessionLog
    {
        public const int MaxEntries = 1000;
        public const int MaxParamsJsonLength = 64 * 1024;
        public const int MaxResultJsonLength = 10 * 1024;
        public const int MaxCodeSnippetLength = 128 * 1024;

        private readonly object _gate = new object();
        private readonly Action<Action>? _marshalToUi;
        private int _nextIndex = 1;

        /// <summary>Test hook for opt-in body caching; defaults to false (privacy-safe redaction).</summary>
        internal static Func<bool>? CacheSendCodeBodiesOverride { get; set; }

        public McpSessionLog(Action<Action>? marshalToUi = null)
        {
            _marshalToUi = marshalToUi;
        }

        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();

        public event Action<McpCallEntry>? EntryAdded;

        public int Count
        {
            get { lock (_gate) return Entries.Count; }
        }

        public void Add(McpCallEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            ApplyPrivacyPolicy(entry);
            if (string.IsNullOrEmpty(entry.CallId)) entry.CallId = Guid.NewGuid().ToString("N");
            if (entry.Timestamp == default) entry.Timestamp = DateTime.Now;

            void Commit()
            {
                lock (_gate)
                {
                    entry.Index = _nextIndex++;
                    while (Entries.Count >= MaxEntries)
                        Entries.RemoveAt(0);
                    Entries.Add(entry);
                }
                EntryAdded?.Invoke(entry);
            }

            if (_marshalToUi != null)
                _marshalToUi(Commit);
            else
                Commit();
        }

        public void Clear()
        {
            void Commit()
            {
                lock (_gate)
                {
                    Entries.Clear();
                    _nextIndex = 1;
                }
            }

            if (_marshalToUi != null)
                _marshalToUi(Commit);
            else
                Commit();
        }

        public static void ApplyPrivacyPolicy(McpCallEntry? entry)
        {
            if (entry == null)
                return;

            // Capture exact pre-redaction/pre-truncation UTF-8 byte sizes if caller did not supply them.
            if (!entry.InputBytes.HasValue)
                entry.InputBytes = Encoding.UTF8.GetByteCount(entry.ParamsJson ?? string.Empty);

            if (!entry.OutputBytes.HasValue)
            {
                var rawOutput = entry.Success ? entry.ResultJson : (entry.ErrorMessage ?? entry.ResultJson);
                entry.OutputBytes = Encoding.UTF8.GetByteCount(rawOutput ?? string.Empty);
            }

            var isSendCode = McpResponsePrivacy.IsSendCodeTool(entry.ToolName);

            entry.ErrorMessage = McpResponsePrivacy.RedactErrorForResponse(entry.ErrorMessage);
            entry.Summary = McpResponsePrivacy.RedactText(entry.Summary);

            var safeResult = NwdCallLog.SafeResult(entry.ToolName ?? string.Empty, entry.ResultJson);
            safeResult = McpResponsePrivacy.RedactResultJson(entry.ToolName, safeResult);
            if (safeResult != null && safeResult.Length > MaxResultJsonLength)
            {
                safeResult = safeResult.Substring(0, MaxResultJsonLength);
                entry.OutputTruncated = true;
            }
            entry.ResultJson = safeResult;

            if (!isSendCode)
            {
                var safeParamsToken = NwdCallLog.SafeParams(entry.ToolName ?? string.Empty, entry.ParamsJson, int.MaxValue);
                if (safeParamsToken.Type != JTokenType.Null)
                {
                    var normalizedParams = safeParamsToken.Type == JTokenType.String
                        ? safeParamsToken.Value<string>()
                        : JsonConvert.SerializeObject(safeParamsToken, Formatting.None);
                    normalizedParams = McpResponsePrivacy.RedactText(normalizedParams);
                    if (normalizedParams != null && normalizedParams.Length > MaxParamsJsonLength)
                    {
                        normalizedParams = normalizedParams.Substring(0, MaxParamsJsonLength) + "... (truncated)";
                        entry.ParamsTruncated = true;
                    }
                    entry.ParamsJson = normalizedParams;
                }
                return;
            }

            var cacheBodies = false;
            try { cacheBodies = CacheSendCodeBodiesOverride?.Invoke() ?? false; }
            catch { }

            var rawCode = ExtractCodeBody(entry.ParamsJson, entry.CodeSnippet);
            var safeSendCodeParams = NwdCallLog.SafeParams(entry.ToolName ?? "send_code", entry.ParamsJson, int.MaxValue);
            var safeJson = safeSendCodeParams.Type == JTokenType.Null
                ? "{}"
                : safeSendCodeParams.Type == JTokenType.String
                    ? safeSendCodeParams.Value<string>() ?? "{}"
                    : JsonConvert.SerializeObject(safeSendCodeParams, Formatting.None);
            safeJson = McpResponsePrivacy.RedactText(safeJson) ?? "{}";

            if (safeJson.Length > MaxParamsJsonLength)
            {
                safeJson = safeJson.Substring(0, MaxParamsJsonLength) + "... (truncated)";
                entry.ParamsTruncated = true;
            }
            entry.ParamsJson = safeJson;

            if (cacheBodies && !string.IsNullOrEmpty(rawCode))
            {
                var displayCode = BakeRedactor.RedactSource(rawCode!);
                if (displayCode.Length > MaxCodeSnippetLength)
                    displayCode = displayCode.Substring(0, MaxCodeSnippetLength) + "... (truncated)";
                entry.CodeSnippet = displayCode;
            }
            else
            {
                entry.CodeSnippet = null;
            }
        }

        private static string? ExtractCodeBody(string? paramsJson, string? codeSnippet)
        {
            if (!string.IsNullOrEmpty(codeSnippet))
                return codeSnippet;
            if (string.IsNullOrWhiteSpace(paramsJson))
                return null;

            try
            {
                var obj = JObject.Parse(paramsJson!);
                var code = obj["code"];
                if (code == null || code.Type == JTokenType.Null)
                    return null;
                return code.Type == JTokenType.String
                    ? code.Value<string>()
                    : JsonConvert.SerializeObject(code, Formatting.None);
            }
            catch
            {
                return null;
            }
        }
    }
}
