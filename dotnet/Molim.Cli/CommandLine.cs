using Molim.Processing;

namespace Molim.Cli;

/// <summary>The command line cannot be understood. Nothing was done.</summary>
internal sealed class UsageException(string message) : Exception(message);

internal abstract record Command
{
    public const string Help = """
        MoLiM, the movie library manager

          molim movies FOLDER [--plan FILE] [--apply] [--log FILE]
          molim series FOLDER [--plan FILE] [--apply] [--log FILE]
              Looks up every folder and loose video in FOLDER, and shows the new names.
              Nothing in FOLDER is changed without --apply.

              --plan FILE   In a preview: also save the plan to this new file.
                            With --apply: do what this saved plan says, without
                            looking anything up again.
              --apply       Rename the folders, move the loose videos into folders of
                            their own, and write the text files.
              --log FILE    A new file for the record of the changes, enough to undo them.
                            Without it, one is made in the logs folder of MoLiM.

          molim import --db FILE FOLDER [FOLDER ...]
              Reads the text files in the folders, with subfolders, into the database FILE.
              The folders are only read.

        The lookups need OMDB_API_KEY and TMDB_API_KEY, as environment variables or in a
        file named .env in the current folder.

        Exit codes: 0 all done, 1 done but something needs a look, 2 nothing was done.
        """;

    /// <summary>Reads the arguments; null asks for the help.</summary>
    /// <exception cref="UsageException"/>
    public static Command? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
            throw new UsageException("No command was given.");
        if (args.Any(a => a is "--help" or "-h" or "-?" or "/?") || args[0] == "help")
            return null;

        return args[0] switch
        {
            "movies" => ProcessCommand.From(LibraryKind.Movies, args),
            "series" => ProcessCommand.From(LibraryKind.Series, args),
            "import" => ImportCommand.From(args),
            _ => throw new UsageException($"Unknown command: {args[0]}"),
        };
    }

    /// <summary>Splits the arguments after the command into folders and options.</summary>
    protected static (List<string> Folders, Dictionary<string, string> Options) Split(IReadOnlyList<string> args, string[] flags, string[] withValue)
    {
        var folders = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            // Windows turns  "D:\Films\" --apply  into one argument with a quote in it.
            if (arg.Contains('"'))
                throw new UsageException($"There is a quotation mark inside an argument: {arg}\nLeave out the \\ before the closing quotation mark.");
            if (!arg.StartsWith('-'))
            {
                folders.Add(arg);
                continue;
            }

            var equals = arg.IndexOf('=');
            var name = equals < 0 ? arg : arg[..equals];
            string value;
            if (flags.Contains(name) && equals < 0)
                value = "";
            else if (!withValue.Contains(name))
                throw new UsageException($"Unknown option for {args[0]}: {arg}");
            else if (equals >= 0)
                value = arg[(equals + 1)..];
            else if (i + 1 < args.Count && !args[i + 1].StartsWith('-'))
                value = args[++i];
            else
                value = "";
            if (withValue.Contains(name) && string.IsNullOrWhiteSpace(value))
                throw new UsageException($"{name} needs a file.");
            if (!options.TryAdd(name, value))
                throw new UsageException($"{name} was given twice.");
        }
        return (folders, options);
    }
}

internal sealed record ProcessCommand(LibraryKind Kind, string Folder, bool Apply, string? PlanFile, string? LogFile) : Command
{
    public static ProcessCommand From(LibraryKind kind, IReadOnlyList<string> args)
    {
        var (folders, options) = Split(args, ["--apply"], ["--plan", "--log"]);
        if (folders.Count != 1)
            throw new UsageException(folders.Count == 0 ? "No folder was given." : $"Only one folder at a time: {string.Join(", ", folders)}");
        var command = new ProcessCommand(
            kind, folders[0], options.ContainsKey("--apply"), options.GetValueOrDefault("--plan"), options.GetValueOrDefault("--log"));
        return command.LogFile is not null && !command.Apply ? throw new UsageException("--log is only for --apply.") : command;
    }
}

internal sealed record ImportCommand(string Database, IReadOnlyList<string> Folders) : Command
{
    public static ImportCommand From(IReadOnlyList<string> args)
    {
        var (folders, options) = Split(args, [], ["--db"]);
        if (!options.TryGetValue("--db", out var database))
            throw new UsageException("No database was given. Add --db FILE.");
        return folders.Count > 0 ? new ImportCommand(database, folders) : throw new UsageException("No folder was given.");
    }
}
