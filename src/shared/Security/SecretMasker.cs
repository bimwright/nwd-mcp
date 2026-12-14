using System;
using System.Text.RegularExpressions;

namespace Bimwright.Nwd.Shared.Security;

public static class SecretMasker
{
    private static readonly Regex TokenField = new("(\"auth_token\"\\s*:\\s*\")[^\"]+(\")", RegexOptions.Compiled);
    private static readonly Regex PrefixedSecret = new(@"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b|-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex LongSecret = new("\\b[A-Za-z0-9+/=]{24,}\\b", RegexOptions.Compiled);

    public static string Mask(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        var s = TokenField.Replace(input, "$1***$2");
        s = PrefixedSecret.Replace(s, "***");
        s = LongSecret.Replace(s, "***");
        return s;
    }
}
