using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

public static class BakeRedactor
{
    private const int MaxStandaloneFileNameWhitespaceRuns = 16;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly string[] ModelExtensions = { ".nwd", ".nwf", ".nwc" };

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

    private static readonly Regex IssueUnixPath = new(
        @"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|\\]+",
        RegexOptions.Compiled,
        RegexTimeout);

    // Require a real filename character immediately before the extension so bare file types
    // ("Expected a .nwd", '.nwf', `.nwc`) are never replaced with <model_file> (BW-REDACT-001 FC-RED-03).
    private static readonly Regex IssueJsonEscapedQuotedModelFile = new Regex(
        @"(?i)\\""[^""\\:*?<>|\r\n]*[^\s(*/<\[{,;'\""`\\/:*?<>|\r\n]\.(?:nwd|nwf|nwc)\\""",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex IssueQuotedModelFile = new Regex(
        @"(?i)(?<q>[""'`])[^""'`:*?<>|\r\n]*[^\s(*/<\[{,;'\""`\\/:*?<>|\r\n]\.(?:nwd|nwf|nwc)\k<q>",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly HashSet<string> LeadingFileStopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "append", "appended", "as", "at", "by", "cannot", "command", "could",
        "failed", "file", "for", "from", "import", "imported", "in", "is", "load", "loaded",
        "missing", "model", "named", "not", "of", "on", "open", "opened", "opens", "opening",
        "or", "path", "please", "save", "saved", "saving", "the", "to", "use", "using", "was", "with"
    };

    private static readonly HashSet<string> LeadingCommandContextWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "can", "command", "could", "please", "the", "would", "you"
    };

    private static readonly HashSet<string> LeadingCommandVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "append", "appended", "import", "imported", "load", "loaded", "open", "opened", "opens", "opening", "save", "saved", "use", "using"
    };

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
        result = TextRedactor.RedactPaths(result);
        result = IssueUnixPath.Replace(result, "<path>");
        result = IssueJsonEscapedQuotedModelFile.Replace(result, "\\\"<model_file>\\\"");
        result = IssueQuotedModelFile.Replace(result, "${q}<model_file>${q}");
        result = RedactModelFileNames(result);
        return result;
    }

    /// <summary>
    /// Redacts standalone/quoted Navisworks filenames (<c>.nwd</c>, <c>.nwf</c>, <c>.nwc</c>)
    /// while leaving bare file-type extensions intact (BW-REDACT-001 FC-RED-02..05).
    /// Shared by <see cref="RedactIssueText"/> and <see cref="ErrorSanitizer"/>.
    /// </summary>
    internal static string RedactModelFileNames(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var result = input;
        foreach (var ext in ModelExtensions)
        {
            result = RedactStandaloneModelFiles(result, ext, "<model_file>");
        }

        return result;
    }

    private static string RedactStandaloneModelFiles(string input, string extension, string replacement)
    {
        var builder = new StringBuilder(input.Length);
        var appendFrom = 0;
        var searchFrom = 0;
        var scanFloor = 0;

        while (searchFrom < input.Length)
        {
            var dot = input.IndexOf(extension, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (dot < 0)
                break;

            var end = dot + extension.Length;
            if (!IsExtensionBoundary(input, end))
            {
                scanFloor = Math.Max(scanFloor, FindContinuationEnd(input, end));
                searchFrom = scanFloor;
                continue;
            }

            if (IsExtensionWithoutName(input, dot))
            {
                scanFloor = Math.Max(scanFloor, end);
                searchFrom = end;
                continue;
            }

            var start = FindStandaloneFileStart(input, dot);
            if (start < appendFrom)
                start = appendFrom;
            if (start < scanFloor)
                start = scanFloor;
            if (start >= end)
            {
                searchFrom = end;
                continue;
            }

            builder.Append(input.Substring(appendFrom, start - appendFrom));
            builder.Append(RedactStandaloneFileName(input.Substring(start, end - start), replacement));
            appendFrom = end;
            searchFrom = end;
        }

        builder.Append(input.Substring(appendFrom, input.Length - appendFrom));
        return builder.ToString();
    }

    private static int FindStandaloneFileStart(string input, int dotIndex)
    {
        var whitespaceRuns = 0;
        var inWhitespaceRun = false;

        for (var i = dotIndex - 1; i >= 0; i--)
        {
            var current = input[i];
            if (IsStandaloneFileBoundary(input, i))
                return i + 1;

            if (char.IsWhiteSpace(current))
            {
                if (!inWhitespaceRun)
                {
                    whitespaceRuns++;
                    if (whitespaceRuns > MaxStandaloneFileNameWhitespaceRuns)
                        return i + 1;
                }

                inWhitespaceRun = true;
                continue;
            }

            inWhitespaceRun = false;
        }

        return 0;
    }

    private static bool IsStandaloneFileBoundary(string input, int index)
    {
        var c = input[index];
        switch (c)
        {
            case '"':
            case '\'':
            case '`':
            case ',':
            case ';':
            case '=':
            case '!':
            case '<':
            case '>':
            case '|':
            case '\\':
            case '/':
            case ':':
            case '*':
            case '?':
            case '\r':
            case '\n':
                return true;
            case '.':
            case ')':
                return index + 1 >= input.Length || char.IsWhiteSpace(input[index + 1]);
            default:
                return false;
        }
    }

    private static bool IsExtensionWithoutName(string input, int dotIndex)
    {
        if (dotIndex == 0)
            return true;

        var before = input[dotIndex - 1];
        return char.IsWhiteSpace(before) || "(*/<[{,;'\"`\\:".IndexOf(before) >= 0;
    }

    private static bool IsExtensionBoundary(string input, int end)
    {
        if (end >= input.Length)
            return true;

        var next = input[end];
        if (next == '.')
        {
            if (end + 1 >= input.Length)
                return true;

            var afterPeriod = input[end + 1];
            return !(char.IsLetterOrDigit(afterPeriod) || afterPeriod == '_' || afterPeriod == '.' || afterPeriod == '-' || afterPeriod == '+');
        }

        return !IsExtensionContinuation(next);
    }

    private static int FindContinuationEnd(string input, int start)
    {
        var i = start;
        if (i < input.Length && input[i] == '.')
        {
            i++;
            while (i < input.Length && IsExtensionContinuation(input[i]))
                i++;
            return i;
        }

        while (i < input.Length && IsExtensionContinuation(input[i]))
            i++;
        return i;
    }

    private static bool IsExtensionContinuation(char c)
        => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '+';

    private static string RedactStandaloneFileName(string value, string replacement)
    {
        var prefix = new StringBuilder();

        while (value.Length > 0 && char.IsWhiteSpace(value[0]))
        {
            prefix.Append(value[0]);
            value = value.Substring(1);
        }

        var commandPrefixLength = FindLeadingCommandPrefixLength(value);
        if (commandPrefixLength > 0)
        {
            prefix.Append(value.Substring(0, commandPrefixLength));
            value = value.Substring(commandPrefixLength);
        }

        while (true)
        {
            var firstSpace = value.IndexOf(' ');
            if (firstSpace <= 0)
                break;

            var firstToken = value.Substring(0, firstSpace);
            if (!LeadingFileStopWords.Contains(firstToken))
                break;

            prefix.Append(value.Substring(0, firstSpace + 1));
            value = value.Substring(firstSpace + 1);
        }

        return prefix + replacement;
    }

    private static int FindLeadingCommandPrefixLength(string value)
    {
        var position = 0;

        while (position < value.Length)
        {
            while (position < value.Length && char.IsWhiteSpace(value[position]))
                position++;
            if (position >= value.Length)
                return 0;

            var tokenStart = position;
            while (position < value.Length && !char.IsWhiteSpace(value[position]))
                position++;

            var token = value.Substring(tokenStart, position - tokenStart)
                .Trim(',', ';', ':', '.', '!', '?', '"', '\'');
            if (LeadingCommandVerbs.Contains(token))
            {
                while (position < value.Length && char.IsWhiteSpace(value[position]))
                    position++;
                return position;
            }

            if (!LeadingCommandContextWords.Contains(token))
                return 0;
        }

        return 0;
    }
}
