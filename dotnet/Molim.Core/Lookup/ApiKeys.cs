namespace Molim.Core.Lookup;

/// <summary>The API keys. A plain class, so that no generated ToString can print them.</summary>
public sealed class ApiKeys(string omdb, string tmdb)
{
    public const string OmdbVariable = "OMDB_API_KEY";
    public const string TmdbVariable = "TMDB_API_KEY";

    /// <summary>Empty when not set.</summary>
    public string Omdb { get; } = omdb;

    /// <summary>Empty when not set.</summary>
    public string Tmdb { get; } = tmdb;

    /// <summary>Takes each key from the environment, or else from the .env file when there is one.</summary>
    public static ApiKeys Load(string? envFile = null) => Load(envFile, Environment.GetEnvironmentVariable);

    /// <param name="environment">In place of the environment variables.</param>
    public static ApiKeys Load(string? envFile, Func<string, string?> environment)
    {
        var file = envFile is not null && File.Exists(envFile) ? ParseEnv(File.ReadAllText(envFile)) : [];
        string Key(string name) => PythonText.Strip(environment(name) ?? file.GetValueOrDefault(name, ""));
        return new ApiKeys(Key(OmdbVariable), Key(TmdbVariable));
    }

    /// <summary>The simple part of the .env format: NAME=value, export, quotes and # comments.</summary>
    internal static Dictionary<string, string> ParseEnv(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line[7..].TrimStart();
            var equals = line.IndexOf('=');
            if (equals <= 0 || line[0] == '#')
                continue;

            var value = line[(equals + 1)..].TrimStart();
            if (value.Length > 0 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) is > 0 and var close)
                value = value[1..close];
            else if (CommentStart(value) is >= 0 and var comment)
                value = value[..comment].TrimEnd();
            values[line[..equals].TrimEnd()] = value;
        }
        return values;
    }

    // A # starts a comment only after a space, so that it can be part of a value.
    private static int CommentStart(string value)
    {
        for (var i = 1; i < value.Length; i++)
        {
            if (value[i] == '#' && char.IsWhiteSpace(value[i - 1]))
                return i;
        }
        return -1;
    }
}
