using System.Globalization;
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

          molim fix-prefixes FOLDER [CHOICE]
              Titles whose prefix (___, __, _, none or zzz_) does not fit the rating in their
              name get the right one. Nothing is looked up.
          molim find-ids FOLDER [--keep-names] [CHOICE]
              Looks up the titles whose text file is missing or has no IMDb id, and writes it.
              What may be another title is only shown. The window can correct those.
          molim refresh FOLDER --older-than MONTHS|--all [--keep-names] [CHOICE]
              Gets the data again, by IMDb id, of the titles that were saved at least so many
              months ago, the oldest first. When the daily limit of OMDb is reached it stops,
              and the same command goes on another day.

              These three look at all titles in FOLDER and in the folders in it that hold
              titles, and change nothing without --apply. MoLiM's window can undo it.
              --keep-names  Change only the text files, and not the names of the folders.
              CHOICE:       [--title NAME] only the title folder with this name (can be
                            repeated), and [--plan FILE] [--apply] [--log FILE] as above

          molim import --db FILE FOLDER [FOLDER ...]
              Reads the text files in the folders, with subfolders, into the database FILE.
              The folders are only read.

          molim stats ratings|decades|genres|directors|actors|missing --db FILE [FILTERS] [OUTPUT]
              Counts by rating, decade and genre, the best directors and actors, and the titles
              with missing data. Reads only the database.
              --titles      (directors, actors) Show the titles that count.
              --best N|all  (directors, actors) How many of the best titles count: 10.
              --least N     (directors, actors) Leave out people with fewer titles: 1 with
                            names in the settings, otherwise 3.
          molim stats sizes --db FILE [FILTERS] [OUTPUT]
              The size of each title's folder. Reads the sizes of the files.
          molim unprocessed FOLDER [FOLDER ...] [OUTPUT]
          molim unprocessed --settings FILE [--group NAME] [OUTPUT]
              The title folders directly in these folders that have no data yet.
          molim prefixes FOLDER [FOLDER ...] [OUTPUT]
          molim prefixes --settings FILE [--group NAME] [OUTPUT]
              The title folders directly in these folders whose prefix (___, __, _, none or
              zzz_) does not fit the rating in their name. Nothing is renamed.
          molim search --db FILE [--director NAME] [--actor NAME] [--genre NAME]
                       [--title TEXT] [--min-rating N] [--year 1995|1990-1999|1990-]
                       [--limit N] [FILTERS] [OUTPUT]
              The titles that match everything given. A part of a name is enough, and
              --director, --actor and --genre can be repeated.

          FILTERS: --folder FOLDER (can be repeated), --kind movies|series,
                   --settings FILE --group NAME (can be repeated),
                   --removed (also titles that are no longer on the disk; not for sizes)
          OUTPUT:  --format table|json|csv, --out FILE (a new file)

          The settings file is described in dotnet\molim.settings.example.json.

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
            "fix-prefixes" => UpdateCommand.From(UpdateKind.Prefixes, args),
            "find-ids" => UpdateCommand.From(UpdateKind.Ids, args),
            "refresh" => UpdateCommand.From(UpdateKind.Refresh, args),
            "import" => ImportCommand.From(args),
            "stats" or "search" or "unprocessed" or "prefixes" => ReportCommand.From(args),
            _ => throw new UsageException($"Unknown command: {args[0]}"),
        };
    }

    /// <summary>Splits the arguments after the command into folders and options.</summary>
    /// <param name="repeatable">Options that may be given more than once.</param>
    protected static (List<string> Folders, Dictionary<string, List<string>> Options) Split(
        IReadOnlyList<string> args, string[] flags, string[] withValue, string[]? repeatable = null)
    {
        var folders = new List<string>();
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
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
                throw new UsageException($"{name} needs a value after it.");
            if (!options.TryAdd(name, [value]))
            {
                if (repeatable?.Contains(name) != true)
                    throw new UsageException($"{name} was given twice.");
                options[name].Add(value);
            }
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
            kind, folders[0], options.ContainsKey("--apply"), options.GetValueOrDefault("--plan")?[0], options.GetValueOrDefault("--log")?[0]);
        return command.LogFile is not null && !command.Apply ? throw new UsageException("--log is only for --apply.") : command;
    }
}

internal sealed record UpdateCommand(
    UpdateKind Kind, string Folder, bool Apply, string? PlanFile, string? LogFile, bool KeepNames, int? OlderThanMonths, IReadOnlyList<string>? Titles) : Command
{
    public static UpdateCommand From(UpdateKind kind, IReadOnlyList<string> args)
    {
        string[] flags = ["--apply", .. kind == UpdateKind.Prefixes ? Array.Empty<string>() : ["--keep-names"], .. kind == UpdateKind.Refresh ? ["--all"] : Array.Empty<string>()];
        string[] withValue = ["--plan", "--log", "--title", .. kind == UpdateKind.Refresh ? ["--older-than"] : Array.Empty<string>()];
        var (folders, options) = Split(args, flags, withValue, ["--title"]);
        if (folders.Count != 1)
            throw new UsageException(folders.Count == 0 ? "No folder was given." : $"Only one folder at a time: {string.Join(", ", folders)}");
        var apply = options.ContainsKey("--apply");
        if (options.ContainsKey("--log") && !apply)
            throw new UsageException("--log is only for --apply.");
        int? months = null;
        if (apply && options.ContainsKey("--plan"))
        {
            // The saved plan already says all of this.
            if (options.Keys.FirstOrDefault(o => o is not ("--apply" or "--plan" or "--log")) is { } extra)
                throw new UsageException($"{extra} is for the preview. A saved plan is applied as it is.");
        }
        else if (kind == UpdateKind.Refresh)
        {
            if (options.ContainsKey("--all") == options.ContainsKey("--older-than"))
                throw new UsageException("Say which titles to refresh: --older-than MONTHS, or --all.");
            if (options.TryGetValue("--older-than", out var value))
                months = int.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and <= 1200 ? number : throw new UsageException($"--older-than needs a number of months: {value[0]}");
        }
        return new UpdateCommand(
            kind, folders[0], apply, options.GetValueOrDefault("--plan")?[0], options.GetValueOrDefault("--log")?[0], options.ContainsKey("--keep-names"), months, options.GetValueOrDefault("--title"));
    }
}

internal sealed record ImportCommand(string Database, IReadOnlyList<string> Folders) : Command
{
    public static ImportCommand From(IReadOnlyList<string> args)
    {
        var (folders, options) = Split(args, [], ["--db"]);
        if (!options.TryGetValue("--db", out var database))
            throw new UsageException("No database was given. Add --db FILE.");
        return folders.Count > 0 ? new ImportCommand(database[0], folders) : throw new UsageException("No folder was given.");
    }
}
