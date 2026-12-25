using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Molim.Reports;

public enum TableFormat
{
    Table,
    Json,
    Csv,
}

/// <param name="Name">The heading, and the field name in JSON.</param>
/// <param name="Width">The most characters in a text table; JSON and CSV have the whole value.</param>
public sealed record Column(string Name, int Width = int.MaxValue);

/// <summary>The result of a report. A value is a text, a whole number, a double or null.</summary>
/// <param name="Total">A last row for the text table and JSON. CSV leaves it out.</param>
public sealed record Table(string Title, IReadOnlyList<Column> Columns, IReadOnlyList<object?[]> Rows, object?[]? Total = null)
{
    /// <summary>The folder that each row is about, for a window that can open it; null when the rows are about something else.</summary>
    public IReadOnlyList<string?>? RowFolders { get; init; }

    /// <param name="ascii">Writes other letters in JSON as \u escapes, which no console or pipe can damage.</param>
    public string Format(TableFormat format, bool ascii = false) => format switch
    {
        TableFormat.Json => ToJson(ascii),
        TableFormat.Csv => ToCsv(CultureInfo.InvariantCulture, ","),
        _ => ToText(),
    };

    private string ToText()
    {
        var lines = new List<string[]> { Columns.Select(c => c.Name).ToArray() };
        lines.AddRange(Rows.Append(Total).OfType<object?[]>().Select(r => r.Select((v, i) => Shorten(Text(v), Columns[i].Width)).ToArray()));
        var widths = Columns.Select((_, i) => lines.Max(l => l[i].Length)).ToArray();
        var numbers = Columns.Select((_, i) => Rows.Any(r => r[i] is not null) && Rows.All(r => r[i] is null or int or long or double)).ToArray();

        var text = new StringBuilder($"{Title}\n\n");
        for (var row = 0; row < lines.Count; row++)
        {
            if (row == 1 || (Total is not null && row == lines.Count - 1))
                text.Append(string.Join("  ", widths.Select(w => new string('-', w)))).Append('\n');
            text.Append(string.Join("  ", lines[row].Select((v, i) => numbers[i] ? v.PadLeft(widths[i]) : v.PadRight(widths[i]))).TrimEnd()).Append('\n');
        }
        if (Rows.Count == 0)
            text.Append("(nothing)\n");
        return text.ToString();
    }

    /// <summary>One line, and no control characters: titles come from the internet, and a console obeys those.</summary>
    private static string Shorten(string value, int width)
    {
        value = string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c));
        if (value.Length <= width)
            return value;
        var end = width - 3;
        return (char.IsHighSurrogate(value[end - 1]) ? value[..(end - 1)] : value[..end]) + "...";
    }

    private string ToJson(bool ascii)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = ascii ? JavaScriptEncoder.Default : JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("title", Title);
            json.WriteStartArray("rows");
            foreach (var row in Rows)
                WriteRow(json, row);
            json.WriteEndArray();
            if (Total is not null)
            {
                json.WritePropertyName("total");
                WriteRow(json, Total);
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private void WriteRow(Utf8JsonWriter json, object?[] row)
    {
        json.WriteStartObject();
        foreach (var (i, column) in Columns.Index())
        {
            json.WritePropertyName(column.Name);
            JsonSerializer.Serialize(json, row[i]);
        }
        json.WriteEndObject();
    }

    /// <summary>With the separator and the decimal mark that Excel expects on a computer with these settings.</summary>
    public string ToCsv(CultureInfo culture) => ToCsv(culture, culture.TextInfo.ListSeparator);

    private string ToCsv(CultureInfo culture, string separator) => string.Concat(
        Rows.Select(r => r.Select(v => Convert.ToString(v, culture) ?? "")).Prepend(Columns.Select(c => c.Name))
            .Select(r => string.Join(separator, r.Select(v => Quote(v, separator))) + "\r\n"));

    private static string Quote(string value, string separator) =>
        value.Contains(separator, StringComparison.Ordinal) || value.AsSpan().IndexOfAny("\"\r\n") >= 0 || value != value.Trim() ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
}
