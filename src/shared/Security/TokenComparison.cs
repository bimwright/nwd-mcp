namespace Bimwright.Nwd.Shared.Security;

public static class TokenComparison
{
    public static bool FixedTimeEquals(string? expected, string? candidate)
    {
        if (expected is null || candidate is null || expected.Length == 0 || expected.Length != candidate.Length)
            return false;
        var diff = 0;
        for (var i = 0; i < expected.Length; i++)
            diff |= expected[i] ^ candidate[i];
        return diff == 0;
    }
}
