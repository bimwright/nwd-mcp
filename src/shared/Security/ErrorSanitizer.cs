using System;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

public static class ErrorSanitizer
{
    private static readonly Regex UnixPathPattern = new(
        @"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|]+",
        RegexOptions.Compiled);

    private static readonly Regex KeyValueSecretPattern = new(
        @"(?i)\b(authorization|api[_\-]?key|password|auth[_\-]?token|token|secret)\s*[:=]\s*[^\s,;""']+",
        RegexOptions.Compiled);

    public static string Sanitize(Exception ex)
        => Sanitize(ex.Message ?? ex.GetType().Name);

    /// <summary>One line, file paths replaced by &lt;path&gt;, model filenames by &lt;model_file&gt;, secrets masked without mangling exception identifiers or bare extensions (BW-REDACT-001).</summary>
    public static string Sanitize(string? message)
    {
        if (message == null || message.Length == 0)
            return string.Empty;
        var msg = message.Replace("\r", " ").Replace("\n", " ").Trim();
        msg = TextRedactor.Redact(msg) ?? string.Empty;
        msg = UnixPathPattern.Replace(msg, "<path>");
        msg = BakeRedactor.RedactModelFileNames(msg);
        msg = KeyValueSecretPattern.Replace(msg, "$1=***");
        return msg;
    }
}
