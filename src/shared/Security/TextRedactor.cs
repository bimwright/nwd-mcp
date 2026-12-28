using System;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

/// <summary>
/// rvt-mcp's targeted redaction for send_code errors and call-log text: Windows/UNC/forward-slash paths
/// become &lt;path&gt;, and <c>sk-</c> keys, bearer tokens, the values of authorization/api_key/password/token/secret
/// JSON fields and connection-string Password=/Pwd= values become ***.
/// Unlike <see cref="SecretMasker"/> it has no blanket long-word mask, which would also hide identifiers
/// such as InvalidOperationException or a long variable name in a compile error.
/// </summary>
public static class TextRedactor
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PemRegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex PemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----[\s\S]*?-----END (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        PemRegexTimeout);

    private static readonly Regex TruncatedPemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----(?:(?:\\r\\n|\\n|\r?\n)(?:(?:Proc-Type|DEK-Info):[^\r\n\\""']+|[A-Za-z0-9+/=]{4,}(?=$|\r|\n|\\r|\\n|""|')))*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        PemRegexTimeout);

    private static readonly Regex UnixPath = new(
        @"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|\\]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private const string PathFileName =
        @"(?:(?:[^\s\\/""'<>|?*:;,()\[\]{}.`]+ +){1,8}[^\s\\/""'<>|?*:;,()\[\]{}`]*\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9_])|[^\s\\/""'<>|?*:;,()\[\]{}`]+)";

    private const string BackslashDirSeg =
        @"(?:[^:\\/\r\n""'<>|?*;\[\]{}`]*[^:\\/\r\n""'<>|?*;\[\]{}`\s]\\(?!\\))";

    private const string EscapedBackslashDirSeg =
        @"(?:[^:\\/\r\n""'<>|?*;\[\]{}`]*[^:\\/\r\n""'<>|?*;\[\]{}`\s]\\\\)";

    private const string ForwardSlashDirSeg =
        @"(?:[^:/\\\r\n""'<>|?*;\[\]{}`]*[^:/\\\r\n""'<>|?*;\[\]{}`\s]/(?!/))";

    private static readonly Regex SingleQuotedPath = new(
        @"'(?:[A-Za-z]:(?:\\\\|\\|/)|\\\\\\\\[^\\/:*?""<>|\r\n]+\\\\|\\\\[^\\/:*?""<>|\r\n]+\\)[^\r\n""]*'(?=[\s.,;:)\]]|$)(?![^\r\n]*(?:\\|[^\s.]\.[A-Za-z]))",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex DoubleQuotedPath = new(
        @"""(?:[A-Za-z]:(?:\\\\|\\|/)|\\\\\\\\[^\\/:*?""<>|\r\n]+\\\\|\\\\[^\\/:*?""<>|\r\n]+\\)[^""\r\n]+""",
        RegexOptions.Compiled,
        RegexTimeout);

    // JSON-escaped UNC and drive paths first, then plain ones (segment-based so spaces inside folder or file
    // names are masked completely without eating trailing prose; BW-REDACT-001 FC-RED-01).
    private static readonly Regex[] PathPatterns =
    {
        new(@"(?i)\\\\\\\\[^\\/:*?""<>|\r\n\s]+\\\\(?:" + EscapedBackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)(?<![A-Za-z0-9_])[A-Z]:\\\\(?:" + EscapedBackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)(?<!\\)\\\\[^\\/:*?""<>|\r\n\s]+\\(?:" + BackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)(?<![A-Za-z0-9_])[A-Z]:\\(?:" + BackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)(?<![A-Za-z0-9_])[A-Z]:/(?:" + ForwardSlashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")", RegexOptions.Compiled, RegexTimeout),
    };

    // Each pattern with its replacement. A JSON secret keeps its key, so the text stays valid JSON.
    private static readonly (Regex Pattern, string Replacement)[] SecretPatterns =
    {
        (new(@"sk-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled, RegexTimeout), "***"),
        (new(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout), "***"),
        (new(@"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout), "***"),
        (new(@"(?i)bearer\s+[A-Za-z0-9_\-\.=+/]+", RegexOptions.Compiled, RegexTimeout), "***"),
        (new(@"(?i)""(authorization|api[_\-]?key|password|auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|token|secret)""\s*:\s*""(?:\\.|[^""\\\r\n])+""", RegexOptions.Compiled, RegexTimeout), "\"$1\":\"***\""),
        (new(@"(?i)\\""(authorization|api[_\-]?key|password|auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|token|secret)\\""\s*:\s*\\""(?:\\[^""\r\n]|[^""\\\r\n])+\\""", RegexOptions.Compiled, RegexTimeout), "\\\"$1\\\":\\\"***\\\""),
        (new(@"(\b(?:auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|api[_\-]?key|password)\b(?::(?!:)[ \t]*|=(?!=)))[^\s,&;'""()\[\]{}<>\\]+", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1***"),
        (new(@"(?i)\b(pwd)\s*=\s*[^;""\s]+", RegexOptions.Compiled, RegexTimeout), "$1=***"),
    };

    public static string? Redact(string? text)
    {
        if (text == null) return null;
        try
        {
            var redacted = text;
            if (redacted.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
            {
                redacted = PemBlock.Replace(redacted, "***");
                if (redacted.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
                    redacted = TruncatedPemBlock.Replace(redacted, "***");
            }
            redacted = RedactPaths(redacted);
            foreach (var (pattern, replacement) in SecretPatterns) redacted = pattern.Replace(redacted, replacement);
            return redacted;
        }
        catch (RegexMatchTimeoutException)
        {
            return "[REDACTED: message timed out during redaction]";
        }
    }

    internal static string RedactPaths(string text)
    {
        var redacted = SingleQuotedPath.Replace(text, "'<path>'");
        redacted = DoubleQuotedPath.Replace(redacted, "\"<path>\"");
        foreach (var pattern in PathPatterns)
        {
            redacted = pattern.Replace(redacted, ReplacePathPreservingTrailingPunctuation);
        }
        redacted = UnixPath.Replace(redacted, "<path>");
        return redacted;
    }

    private static string ReplacePathPreservingTrailingPunctuation(Match match)
    {
        var value = match.Value;
        var trimmed = value.TrimEnd('.', ',', ';');
        return "<path>" + value.Substring(trimmed.Length);
    }
}
