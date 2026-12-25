using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Molim.Core;

/// <summary>
/// The few text and number rules of Python that MoLiM's folder names and files
/// depend on, where .NET's own differ. Nothing here depends on the culture.
/// </summary>
internal static partial class PythonText
{
    /// <summary>Python's <c>\s</c>, for use in a pattern: also the separators 1C to 1F.</summary>
    public const string Space = @"[\s\x1c-\x1f]";

    // Python's int() and float() allow single underscores between digits.
    private const string Digits = "[0-9]+(?:_[0-9]+)*";

    [GeneratedRegex(@"^[+-]?" + Digits + @"\z", RegexOptions.CultureInvariant)]
    private static partial Regex IntPattern();

    [GeneratedRegex(@"^[+-]?(?:" + Digits + @"(?:\.(?:" + Digits + @")?)?|\." + Digits + @")(?:[eE][+-]?" + Digits + @")?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex FloatPattern();

    /// <summary>The text in quotes with unreadable characters escaped, as Python's repr shows it.</summary>
    public static string Quote(string text)
    {
        var quote = text.Contains('\'') && !text.Contains('"') ? '"' : '\'';
        var quoted = new StringBuilder().Append(quote);
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value == quote || value == '\\')
                quoted.Append('\\').Append((char)value);
            else if (value is '\n' or '\r' or '\t')
                quoted.Append(value == '\n' ? "\\n" : value == '\r' ? "\\r" : "\\t");
            else if (value == ' ' || Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator))
                quoted.Append(rune.ToString());
            else
                quoted.Append(value < 0x100 ? $"\\x{value:x2}" : value < 0x10000 ? $"\\u{value:x4}" : $"\\U{value:x8}");
        }
        return quoted.Append(quote).ToString();
    }

    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    /// <summary>str.strip()</summary>
    public static string Strip(string text)
    {
        var start = 0;
        while (start < text.Length && IsSpace(text[start]))
            start++;
        return RStrip(text[start..]);
    }

    /// <summary>str.rstrip()</summary>
    public static string RStrip(string text)
    {
        var end = text.Length;
        while (end > 0 && IsSpace(text[end - 1]))
            end--;
        return text[..end];
    }

    /// <summary>" ".join(text.split())</summary>
    public static string JoinWords(string text) =>
        string.Join(' ', new string([.. text.Select(c => IsSpace(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// text[start:end], counted in code points. A negative position counts from
    /// the end, and a position outside the text is moved to its edge.
    /// </summary>
    public static string Slice(string text, int start, int end)
    {
        // Where each code point begins, and the end of the text.
        var offsets = new List<int>(text.Length + 1);
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
            offsets.Add(i);
        var count = offsets.Count;
        offsets.Add(text.Length);

        int Position(int index) => Math.Clamp(index < 0 ? index + count : index, 0, count);
        var (from, to) = (Position(start), Position(end));
        return from < to ? text[offsets[from]..offsets[to]] : "";
    }

    /// <summary>str.find(), as a code point position; -1 when absent.</summary>
    public static int Find(string text, string value)
    {
        var index = text.IndexOf(value, StringComparison.Ordinal);
        return index < 0 ? -1 : CodePointIndex(text, index);
    }

    /// <summary>The code point position of a position in a .NET string.</summary>
    public static int CodePointIndex(string text, int index)
    {
        var count = 0;
        for (var i = 0; i < index; i += char.IsSurrogatePair(text, i) ? 2 : 1)
            count++;
        return count;
    }

    /// <summary>int(text)</summary>
    /// <exception cref="FormatException">Python raises ValueError, or the number does not fit an int.</exception>
    public static int ParseInt(string text) =>
        ParseLong(text) is var value and >= int.MinValue and <= int.MaxValue
            ? (int)value
            : throw new FormatException($"Not a whole number that fits: '{text}'");

    /// <summary>int(text)</summary>
    /// <exception cref="FormatException">Python raises ValueError, or the number does not fit a long.</exception>
    public static long ParseLong(string text)
    {
        var number = Normalize(text);
        if (IntPattern().IsMatch(number)
            && long.TryParse(number.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new FormatException($"Not a whole number: '{text}'");
    }

    /// <summary>float(text)</summary>
    /// <exception cref="FormatException">Python raises ValueError.</exception>
    public static double ParseFloat(string text)
    {
        var number = Normalize(text);
        if (FloatPattern().IsMatch(number))
            return double.Parse(number.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture);

        return number.ToLowerInvariant() switch
        {
            "nan" or "+nan" or "-nan" => double.NaN,
            "inf" or "+inf" or "infinity" or "+infinity" => double.PositiveInfinity,
            "-inf" or "-infinity" => double.NegativeInfinity,
            _ => throw new FormatException($"Not a number: '{text}'"),
        };
    }

    /// <summary>str(value) of a float: "8.0", "7.5", "1e-05".</summary>
    public static string Format(double value)
    {
        if (double.IsNaN(value))
            return "nan";
        if (double.IsInfinity(value))
            return value > 0 ? "inf" : "-inf";
        var sign = double.IsNegative(value) ? "-" : "";
        if (value == 0)
            return sign + "0.0";

        // Both languages find the same shortest digits; only the layout differs.
        var parts = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture).Split('E');
        var whole = parts[0].Split('.');
        var digits = whole[0] + (whole.Length > 1 ? whole[1] : "");
        var point = whole[0].Length + (parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0);
        point -= digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');

        if (point is > 16 or < -3)
        {
            var exponent = point - 1;
            var mantissa = digits.Length > 1 ? $"{digits[0]}.{digits[1..]}" : digits;
            return $"{sign}{mantissa}e{(exponent < 0 ? '-' : '+')}{Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture)}";
        }
        if (point <= 0)
            return sign + "0." + new string('0', -point) + digits;
        if (point >= digits.Length)
            return sign + digits.PadRight(point, '0') + ".0";
        return sign + digits[..point] + "." + digits[point..];
    }

    /// <summary>
    /// round(value, 1). Python rounds the exact value and takes the even digit only on an exact tie, where
    /// Math.Round multiplies by ten first and so rounds 7.35, which is a little less, up to 7.4.
    /// </summary>
    public static double RoundToTenth(double value)
    {
        // Only a quarter and three quarters are exact ties; ten times such a number is exact too.
        if (value * 4 == Math.Floor(value * 4) && value * 2 != Math.Floor(value * 2))
            return Math.Round(value * 10, MidpointRounding.ToEven) / 10;
        return double.Parse(value.ToString("F1", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    public static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The number of a text made only of <paramref name="length"/> decimal digits of any script, or null.
    /// </summary>
    public static int? DigitsOnly(string text, int length)
    {
        var (count, value) = (0, 0);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsDigit(rune) || ++count > length)
                return null;
            value = value * 10 + (int)Rune.GetNumericValue(rune);
        }
        return count == length ? value : null;
    }

    /// <summary>What int() and float() do first: drop the space around a number and turn digits of any script into 0 to 9.</summary>
    private static string Normalize(string text)
    {
        // For a text of ASCII only, Python does not count 1C to 1F as space here.
        if (Ascii.IsValid(text))
            return text.Trim(' ', '\t', '\n', '\v', '\f', '\r');

        var number = new StringBuilder();
        foreach (var rune in Strip(text).EnumerateRunes())
        {
            if (Rune.IsDigit(rune))
                number.Append((char)('0' + (int)Rune.GetNumericValue(rune)));
            else
                number.Append(rune.ToString());
        }
        return number.ToString();
    }
}
