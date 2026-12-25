using System.Text;

namespace Molim.Processing;

/// <summary>What Windows allows as the name of a file or folder. The same rules hold everywhere, because libraries are on Windows shares.</summary>
internal static class WindowsNames
{
    /// <summary>The longest name of one file or folder, in UTF-16 units.</summary>
    public const int Longest = 255;

    /// <summary>
    /// The name with other characters where Windows forbids them, and without the spaces and dots at its end,
    /// which Windows drops by itself.
    /// </summary>
    public static string Clean(string name)
    {
        var clean = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            switch (c)
            {
                case '"':
                    clean.Append('\'');
                    break;
                case ':':
                    clean.Append(" -");
                    break;
                case '/' or '\\' or '|':
                    clean.Append('-');
                    break;
                case '?' or '*' or '<' or '>':
                    break;
                default:
                    clean.Append(c < ' ' ? ' ' : c);
                    break;
            }
        }
        return TrimEnd(clean.ToString());
    }

    public static string TrimEnd(string name) => name.TrimEnd(' ', '.');

    /// <summary>True for a name that is one part of a path, never a path itself.</summary>
    public static bool IsPlain(string name) =>
        name.Trim(' ', '.').Length > 0 && !name.Any(c => c < ' ' || c is '/' or '\\' or ':' or '|' or '?' or '*' or '<' or '>' or '"');

    /// <summary>"Heat.1995" and ".mkv" of "Heat.1995.mkv". A name that only starts with dots has no extension, as in Python.</summary>
    public static (string Stem, string Extension) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 || name.AsSpan(0, dot).TrimStart('.').IsEmpty ? (name, "") : (name[..dot], name[dot..]);
    }
}
