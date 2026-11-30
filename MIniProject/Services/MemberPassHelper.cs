namespace MIniProject.Services;

public static class MemberPassHelper
{
    public const string Prefix = "MEM-";

    public static string BuildPassCode(string userId) =>
        $"{Prefix}{userId.Trim().ToUpperInvariant()}";

    public static bool TryParseUserId(string? passCode, out string userId)
    {
        userId = string.Empty;
        if (string.IsNullOrWhiteSpace(passCode))
        {
            return false;
        }

        var raw = passCode.Trim().ToUpperInvariant();
        if (!raw.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var code = raw[Prefix.Length..];
        if (code.Length == 0)
        {
            return false;
        }

        // Prefixed member codes: M0001
        if (EntityCodePrefixes.TryParseNumber(code, EntityCodePrefixes.Member, out _))
        {
            userId = code;
            return true;
        }

        // Legacy GUID pass codes (MEM- + 32 hex chars without dashes)
        if (code.Length == 32 && code.All(Uri.IsHexDigit))
        {
            userId = $"{code[..8]}-{code[8..12]}-{code[12..16]}-{code[16..20]}-{code[20..]}".ToLowerInvariant();
            return Guid.TryParse(userId, out _);
        }

        return false;
    }
}
