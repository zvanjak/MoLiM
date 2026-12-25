using System.Text.Json;

namespace Molim.Core.Lookup;

/// <summary>
/// Reads fields of the services' answers. Both leave out what they do not know, or send null, "", "N/A" or a
/// number as text, so nothing here fails on an unexpected value.
/// </summary>
internal static class JsonFields
{
    /// <summary>The field, or null when it is absent or null.</summary>
    public static JsonElement? Field(this JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    /// <summary>The text or number as text; null when absent or empty.</summary>
    public static string? Text(this JsonElement item, string name) => AsText(item.Field(name));

    /// <summary>As <see cref="Text"/>, and "N/A" is null too.</summary>
    public static string? Known(this JsonElement item, string name) =>
        item.Text(name) is { } text && text != "N/A" ? text : null;

    /// <summary>The items of an array field; none when it is anything else.</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement item, string name) =>
        item.Field(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>The texts of one field in each item of an array.</summary>
    public static List<string> Names(this JsonElement item, string array, string name = "name") =>
        [.. item.Items(array).Select(i => i.Text(name)).OfType<string>()];

    /// <summary>A whole number, or null. A fraction is cut off.</summary>
    public static int? Int(this JsonElement item, string name)
    {
        if (item.Field(name) is { ValueKind: JsonValueKind.Number } number)
            return number.TryGetDouble(out var value) && Math.Abs(value) <= int.MaxValue ? (int)value : null;
        return ToInt(item.Known(name));
    }

    /// <summary>A number, or null; also for 0, which TMDb sends when nobody has voted.</summary>
    public static double? NonZero(this JsonElement item, string name) =>
        ToDouble(item.Known(name)) is { } value && value != 0 ? value : null;

    public static string? AsText(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text when text.GetString() is { Length: > 0 } s => s,
        { ValueKind: JsonValueKind.Number } number => number.GetRawText(),
        _ => null,
    };

    public static int? ToInt(string? text)
    {
        try
        {
            return text is null ? null : PythonText.ParseInt(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static double? ToDouble(string? text)
    {
        try
        {
            return text is null ? null : PythonText.ParseFloat(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The year of "2008-01-20", or null.</summary>
    public static int? YearOf(string? date) => date is null ? null : ToInt(PythonText.Slice(date, 0, 4));
}
