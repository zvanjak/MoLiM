namespace Molim.Core.Lookup;

/// <summary>IMDb ids: "tt" and at least seven digits.</summary>
public static class ImdbId
{
    /// <summary>
    /// "tt0133093" for that id, for "133093" as older files have it, and for "TT0133093".
    /// Null for "0", which stands for an unknown id, and for anything else.
    /// </summary>
    public static string? Normalize(string? id)
    {
        var digits = PythonText.Strip(id ?? "");
        if (digits == "0")
            return null;
        if (digits.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            digits = digits[2..];
        return digits.Length > 0 && digits.All(char.IsAsciiDigit) ? "tt" + digits.TrimStart('0').PadLeft(7, '0') : null;
    }

    internal static bool IsValid(string? id) =>
        id is { Length: > 2 } && id.StartsWith("tt", StringComparison.Ordinal) && id.Skip(2).All(char.IsAsciiDigit);

    internal static void Require(string? id)
    {
        if (!IsValid(id))
            throw new ArgumentException($"Expected an IMDb id such as tt0133093, got '{id}'.", nameof(id));
    }
}
