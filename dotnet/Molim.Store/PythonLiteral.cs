using System.Globalization;
using System.Text;

namespace Molim.Store;

/// <summary>
/// Reads the lists and dictionaries that the cinemagoer versions wrote as Python source, such as
/// ['France', 'Germany'] and {'Budget': '$10,000,000'}. Their items can be texts, numbers, None, True and
/// False; anything else is not read.
/// </summary>
internal sealed class PythonLiteral
{
    private readonly string _text;
    private int _at;

    private PythonLiteral(string text) => _text = text;

    /// <summary>The items as text, or null when the text is not such a list.</summary>
    public static List<string>? List(string text) => Read(text, literal =>
    {
        var items = new List<string>();
        literal.Items('[', ']', () => items.Add(literal.Item()));
        return items;
    });

    /// <summary>Names and values as text, in their order, or null when the text is not such a dictionary.</summary>
    public static Dictionary<string, string>? Dictionary(string text) => Read(text, literal =>
    {
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        literal.Items('{', '}', () =>
        {
            var name = literal.Item();
            literal.Expect(':');
            items[name] = literal.Item();
        });
        return items;
    });

    private static T? Read<T>(string text, Func<PythonLiteral, T> read) where T : class
    {
        try
        {
            var literal = new PythonLiteral(text);
            var value = read(literal);
            return literal.Peek() == '\0' ? value : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void Items(char open, char close, Action item)
    {
        Expect(open);
        while (Peek() != close)
        {
            item();
            if (Peek() != close)
                Expect(',');
        }
        _at++;
    }

    /// <summary>The next character after white space, or \0 at the end.</summary>
    private char Peek()
    {
        while (_at < _text.Length && _text[_at] is ' ' or '\t' or '\f' or '\r' or '\n')
            _at++;
        return _at < _text.Length ? _text[_at] : '\0';
    }

    private void Expect(char wanted)
    {
        if (Peek() != wanted)
            throw new FormatException();
        _at++;
    }

    private string Item()
    {
        if (Peek() is '\'' or '"')
        {
            // Texts that follow each other are one text.
            var text = new StringBuilder();
            while (Peek() is '\'' or '"')
                Quoted(text);
            return text.ToString();
        }

        var start = _at;
        while (_at < _text.Length && (char.IsAsciiLetterOrDigit(_text[_at]) || _text[_at] is '.' or '-'))
            _at++;
        var word = _text[start.._at];
        if (word is "None" or "True" or "False")
            return word;
        // Whole and simple decimal numbers, which Python prints as they are written.
        var digits = word.StartsWith('-') ? word[1..] : word;
        if (digits == "0" || (digits.Length > 0 && digits[0] is >= '1' and <= '9' && digits.All(char.IsAsciiDigit)))
            return word;
        if (word.Contains('.') && double.TryParse(word, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return Core.PythonText.Format(number);
        throw new FormatException();
    }

    private void Quoted(StringBuilder text)
    {
        var quote = _text[_at++];
        // '' is empty, but ''' opens a text of several lines, which nothing here writes.
        if (_at + 1 < _text.Length && _text[_at] == quote && _text[_at + 1] == quote)
            throw new FormatException();
        while (true)
        {
            var c = Next();
            if (c == quote)
                return;
            if (c is '\n' or '\r')
                throw new FormatException();
            if (c == '\\')
                Escape(text);
            else
                text.Append(c);
        }
    }

    private void Escape(StringBuilder text)
    {
        var c = Next();
        switch (c)
        {
            case '\n': break;
            case '\\' or '\'' or '"': text.Append(c); break;
            case 'a': text.Append('\a'); break;
            case 'b': text.Append('\b'); break;
            case 'f': text.Append('\f'); break;
            case 'n': text.Append('\n'); break;
            case 'r': text.Append('\r'); break;
            case 't': text.Append('\t'); break;
            case 'v': text.Append('\v'); break;
            case 'x': text.Append((char)Hex(2)); break;
            case 'u': text.Append((char)Hex(4)); break;
            case 'U':
                var rune = Hex(8);
                text.Append(Rune.IsValid(rune) ? new Rune(rune).ToString() : throw new FormatException());
                break;
            case 'N' or (>= '0' and <= '7'): throw new FormatException();
            default: text.Append('\\').Append(c); break;
        }
    }

    private int Hex(int length)
    {
        if (_at + length > _text.Length || !_text.AsSpan(_at, length).ToString().All(char.IsAsciiHexDigit))
            throw new FormatException();
        var value = int.Parse(_text.AsSpan(_at, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        _at += length;
        return value;
    }

    private char Next() => _at < _text.Length ? _text[_at++] : throw new FormatException();
}
