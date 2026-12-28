using System;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

public static class SecretMasker
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    // Complete multiline (or escaped-\n) PEM private key blocks
    private static readonly Regex PemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----[\s\S]*?-----END (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Truncated / unclosed PEM private key blocks (header + optional armor headers/base64 lines)
    private static readonly Regex TruncatedPemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----(?:(?:\\r\\n|\\n|\r?\n)(?:(?:Proc-Type|DEK-Info):[^\r\n\\""']+|[A-Za-z0-9+/=]{4,}(?=$|\r|\n|\\r|\\n|""|')))*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex TokenField = new("(\"auth_token\"\\s*:\\s*\")[^\"]+(\")", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex JsonSecretField = new(
        @"(""(?:auth[_-]?token|token|access[_-]?token|refresh[_-]?token|secret|client[_-]?secret|api[_-]?key|password)""\s*:\s*"")(?:\\.|[^""\\\r\n])+("")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex EscapedJsonSecretField = new(
        @"(\\""(?:auth[_-]?token|token|access[_-]?token|refresh[_-]?token|secret|client[_-]?secret|api[_-]?key|password)\\""\s*:\s*\\"")(?:\\[^""\r\n]|[^""\\\r\n])+(\\"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex BearerSecret = new(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex PrefixedSecret = new(@"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex KeyValueSecret = new(@"(?i)\b(auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|secret|client[_-]?secret|authorization|token)\b['""]?\s*[:=]\s*['""]?[^'""\s,;}]+['""]?", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex LongSecret = new("\\b[A-Za-z0-9+/=]{24,}\\b", RegexOptions.Compiled, RegexTimeout);

    public static string Mask(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        var s = MaskPem(input!, "***");
        s = TokenField.Replace(s, "$1***$2");
        s = JsonSecretField.Replace(s, "$1***$2");
        s = EscapedJsonSecretField.Replace(s, "$1***$2");
        s = PrefixedSecret.Replace(s, "***");
        s = LongSecret.Replace(s, "***");
        return s;
    }

    /// <summary>
    /// Masks structured credentials (Bearer tokens, prefixed provider keys, full/truncated PEM private key blocks, and key-value secrets)
    /// with <c>[REDACTED]</c> without running the <see cref="LongSecret"/> heuristic, so prose identifiers
    /// (e.g. 24+ char PascalCase CAD/API names) stay intact and over-limit fields are not shrunk past validation.
    /// </summary>
    public static string MaskStructured(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        var s = MaskPem(input!, "[REDACTED]");
        s = BearerSecret.Replace(s, "Bearer [REDACTED]");
        s = PrefixedSecret.Replace(s, "[REDACTED]");
        s = JsonSecretField.Replace(s, "$1[REDACTED]$2");
        s = EscapedJsonSecretField.Replace(s, "$1[REDACTED]$2");
        return KeyValueSecret.Replace(s, match => match.Groups[1].Value + "=[REDACTED]");
    }

    private static string MaskPem(string input, string replacement)
    {
        if (input.IndexOf("-----BEGIN ", StringComparison.Ordinal) < 0)
            return input;
        var s = PemBlock.Replace(input, replacement);
        if (s.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
            s = TruncatedPemBlock.Replace(s, replacement);
        return s;
    }
}
