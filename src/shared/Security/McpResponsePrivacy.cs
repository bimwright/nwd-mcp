#nullable enable
using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Security
{
    /// <summary>
    /// Privacy redaction helpers for in-memory session history entries, wrapping
    /// TextRedactor, ErrorSanitizer, SecretMasker, and BakeRedactor so file paths,
    /// secrets, and arbitrary script payloads are sanitized before display.
    /// </summary>
    public static class McpResponsePrivacy
    {
        private static readonly Regex UnixPathPattern = new Regex(
            @"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|\\]+",
            RegexOptions.Compiled);

        public static object? RedactDataForResponse(string? toolName, object? data)
        {
            if (!IsSendCodeTool(toolName) || data == null)
                return data;

            try
            {
                var json = JsonConvert.SerializeObject(data, Formatting.None);
                var redacted = RedactSendCodePayload(json);
                return JToken.Parse(redacted!);
            }
            catch
            {
                return new JObject
                {
                    ["result"] = RedactSendCodePayload(data.ToString())
                };
            }
        }

        public static string? RedactResultJson(string? toolName, string? resultJson)
        {
            if (string.IsNullOrEmpty(resultJson))
                return resultJson;

            return IsSendCodeTool(toolName)
                ? RedactSendCodePayload(resultJson)
                : RedactText(resultJson);
        }

        public static string? RedactErrorForResponse(string? error)
        {
            if (string.IsNullOrEmpty(error))
                return error;

            var sanitized = ErrorSanitizer.Sanitize(error);
            return SecretMasker.MaskStructured(sanitized);
        }

        public static string? RedactText(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var redacted = TextRedactor.Redact(text) ?? string.Empty;
            redacted = UnixPathPattern.Replace(redacted, "<path>");
            return SecretMasker.MaskStructured(redacted);
        }

        internal static bool IsSendCodeTool(string? toolName)
            => string.Equals(toolName, "send_code", StringComparison.OrdinalIgnoreCase)
               || string.Equals(toolName, "nwd_send_code", StringComparison.OrdinalIgnoreCase);

        private static string? RedactSendCodePayload(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            // Keep valid JSON structure when possible; fall back to BakeRedactor for raw text.
            try
            {
                var token = JToken.Parse(text!);
                RedactTokenStrings(token);
                return JsonConvert.SerializeObject(token, Formatting.None);
            }
            catch
            {
                return BakeRedactor.RedactIssueText(SecretMasker.MaskStructured(text));
            }
        }

        private static void RedactTokenStrings(JToken token)
        {
            if (token is JValue val && val.Type == JTokenType.String)
            {
                var s = val.Value<string>();
                if (!string.IsNullOrEmpty(s))
                    val.Value = BakeRedactor.RedactIssueText(SecretMasker.MaskStructured(s));
                return;
            }

            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    if (prop.Value.Type == JTokenType.String && IsSecretKey(prop.Name))
                        prop.Value = "***";
                    else
                        RedactTokenStrings(prop.Value);
                }
                return;
            }

            if (token is JArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                    RedactTokenStrings(arr[i]);
            }
        }

        private static bool IsSecretKey(string name)
        {
            var lower = (name ?? string.Empty).ToLowerInvariant();
            return lower == "authorization" || lower == "password" || lower == "passwd" || lower == "pwd"
                || lower == "secret" || lower == "token"
                || lower.EndsWith("_key", StringComparison.Ordinal)
                || lower.EndsWith("_token", StringComparison.Ordinal)
                || lower.EndsWith("_secret", StringComparison.Ordinal);
        }
    }
}
