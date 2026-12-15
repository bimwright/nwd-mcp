using System;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

public static class BakeRedactor
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private const string SecretKeyGroup =
        @"(authorization|(?:api|private|secret)[_\-]?key|password|passwd|pwd|(?:auth|access|refresh|api)?[_\-]?token|(?:client[_\-]?)?secret)";

    private static readonly Regex AssignmentSecret = new Regex(
        @"(?i)\b(api[_-]?key|auth[_-]?token|password|secret|token)\b\s*=\s*[""'][^""']+[""']",
        RegexOptions.Compiled);

    private static readonly Regex IssueUrl = new Regex(
        @"(?i)https?:(?://|\\/\\/)(?:\\/|[^\s""'<>`)\\\]])+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueJsonSecret = new Regex(
        @"(?i)""" + SecretKeyGroup + @"""\s*:\s*""(?:\\.|[^""\\])+""",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueSkToken = new Regex(
        @"\bsk-[A-Za-z0-9_\-]{10,}",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueBearer = new Regex(
        @"(?i)\bBearer\s+(?:[A-Za-z0-9._~+/=-]{8,}|(?=[A-Za-z0-9._~+/=-]*[0-9._~+/=-])[A-Za-z0-9._~+/=-]{4,})",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueAuthBasic = new Regex(
        @"(?i)\b(authorization)\s*[:=]\s*Basic\s+[A-Za-z0-9+/=_-]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueJsonEscapedQuotedSecret = new Regex(
        @"(?i)\b" + SecretKeyGroup + @"\b\s*[:=]\s*\\""(?:\\(?!"").|[^""\\])*\\""",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueQuotedSecret = new Regex(
        @"(?i)\b" + SecretKeyGroup + @"\b\s*[:=]\s*(?:""(?:\\.|[^""\\])*""|'[^']*')",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueUnquotedSecret = new Regex(
        @"(?i)\b" + SecretKeyGroup + @"\b\s*[:=]\s*[^\s,;""'\\`}\]]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex[] IssueWindowsPaths =
    {
        new(@"(?i)\\\\\\\\[^\\/:*?""<>|\r\n]+(?:\\\\[^\\/:*?""<>|\r\n]+)+", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)\b[A-Z]:(?:\\\\[^\\/:*?""<>|\r\n]+)+", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)\\\\[^\\/:*?""<>|\r\n]+(?:\\[^\\/:*?""<>|\r\n]+)+", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)\b[A-Z]:\\(?:[^\\/:*?""<>|\r\n]+\\)*[^\\/:*?""<>|\r\n]+", RegexOptions.Compiled, RegexTimeout),
        new(@"(?i)\b[A-Z]:/(?:[^\\/:*?""<>|\r\n]+/)*[^\\/:*?""<>|\r\n]+", RegexOptions.Compiled, RegexTimeout),
        new(@"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|\\]+", RegexOptions.Compiled, RegexTimeout),
    };

    private static readonly Regex IssueJsonEscapedQuotedModelFile = new Regex(
        @"(?i)\\""[^""\\:*?<>|\r\n]+\.(?:nwd|nwf|nwc)\\""",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueQuotedModelFile = new Regex(
        @"(?i)(?<q>[""'`])[^""'`:*?<>|\r\n]+\.(?:nwd|nwf|nwc)\k<q>",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueStandaloneModelFile = new Regex(
        @"(?i)[^\s""'`<>|*?:,;(){}\[\]]+\.(?:nwd|nwf|nwc)(?![A-Za-z0-9_])",
        RegexOptions.Compiled,
        RegexTimeout);

    public static string RedactSource(string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source;
        }

        return SecretMasker.Mask(AssignmentSecret.Replace(source, match =>
        {
            var key = match.Groups[1].Value;
            return key + " = \"<secret>\"";
        }));
    }

    public static string RedactIssueText(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        // Order matters: URLs and secrets must be masked before greedy unquoted path patterns
        // (which can absorb trailing text on the same line, including "https" before "://" or
        // an assignment key before a quoted secret).
        var result = IssueUrl.Replace(input, "<url>");
        result = IssueJsonSecret.Replace(result, "\"$1\":\"***\"");
        result = IssueSkToken.Replace(result, "***");
        result = IssueBearer.Replace(result, "***");
        result = IssueAuthBasic.Replace(result, "$1=***");
        result = IssueJsonEscapedQuotedSecret.Replace(result, "$1=\\\"***\\\"");
        result = IssueQuotedSecret.Replace(result, "$1=***");
        result = IssueUnquotedSecret.Replace(result, "$1=***");
        foreach (var pathPattern in IssueWindowsPaths)
        {
            result = pathPattern.Replace(result, "<path>");
        }
        result = IssueJsonEscapedQuotedModelFile.Replace(result, "\\\"<model_file>\\\"");
        result = IssueQuotedModelFile.Replace(result, "${q}<model_file>${q}");
        result = IssueStandaloneModelFile.Replace(result, "<model_file>");
        return result;
    }
}
