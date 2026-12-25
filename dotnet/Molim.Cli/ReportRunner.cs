using System.Text;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;

namespace Molim.Cli;

/// <summary>Runs a report. It writes to the output or to a new file, and to nothing else.</summary>
internal static class ReportRunner
{
    /// <returns>False when a folder could not be read.</returns>
    public static bool Run(ReportCommand command, TextWriter output, TextWriter errors, CancellationToken cancel)
    {
        // Said now and not after the work.
        if (command.OutputFile is { } file && LibraryFolder.Exists(file))
            throw new ReportException($"The result cannot be saved over an existing file: {file}");
        var settings = command.SettingsFile is null ? null : ReportSettings.Load(command.SettingsFile);
        IReadOnlyList<string> grouped = [.. command.Groups.SelectMany(g => settings!.Group(g))];
        var complete = true;
        void Unread(string line)
        {
            complete = false;
            errors.WriteLine(line);
        }

        Table table;
        IEnumerable<string> library;
        if (command.Kind is ReportKind.Unprocessed or ReportKind.Prefixes)
        {
            IReadOnlyList<string> folders = [.. command.Folders, .. grouped];
            if (folders.Count == 0)
                folders = [.. settings!.Groups.Values.SelectMany(g => g)];
            if (folders.Count == 0)
                throw new ReportException("The settings file has no folders in its groups.");
            library = folders;
            RequireOutside(command.OutputFile, library);
            table = command.Kind == ReportKind.Prefixes ? DiskReports.Prefixes(folders, Unread) : DiskReports.Unprocessed(folders, Unread);
        }
        else
        {
            var all = LibraryReader.Read(command.Database!);
            library = all.SelectMany(t => t.Folders);
            RequireOutside(command.OutputFile, library);
            var folders = command.Folders.Select(Path.GetFullPath).Concat(grouped).ToList();
            var titles = LibraryReports.Select(all, command.Titles, folders.Count > 0 ? folders : null, command.Removed);
            table = Make(command, settings, all, titles, errors, Unread, cancel);
        }

        if (command.OutputFile is not { } path)
        {
            output.Write(table.Format(command.Format, ascii: true));
            return complete;
        }
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            // Excel reads a CSV file as UTF-8 only with this mark; JSON must not have it.
            stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: command.Format == TableFormat.Csv).GetPreamble());
            stream.Write(Encoding.UTF8.GetBytes(table.Format(command.Format)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ReportException($"The result cannot be saved: {e.Message}");
        }
        output.WriteLine($"{table.Title}\nSaved in {Path.GetFullPath(path)}");
        return complete;
    }

    private static Table Make(
        ReportCommand command, ReportSettings? settings, IReadOnlyList<LibraryTitle> all, IReadOnlyList<LibraryTitle> titles,
        TextWriter errors, Action<string> unread, CancellationToken cancel)
    {
        switch (command.Kind)
        {
            case ReportKind.Ratings:
                return LibraryReports.Ratings(titles);
            case ReportKind.Decades:
                return LibraryReports.Decades(titles);
            case ReportKind.Genres:
                return LibraryReports.Genres(titles);
            case ReportKind.Missing:
                return LibraryReports.Missing(titles);
            case ReportKind.Sizes:
                return DiskReports.Sizes(titles, unread, cancel);
            case ReportKind.Search:
                return LibraryReports.Search(titles, command.Query, command.Limit);
            default:
                var actors = command.Kind == ReportKind.Actors;
                var names = LibraryReports.NamesFor(actors, settings, all);
                // Among everybody, a person with one good title would be ahead of all the others.
                return LibraryReports.People(titles, actors, names, command.Best, command.Least ?? (names is null ? 3 : 1), command.ShowTitles,
                    name => errors.WriteLine($"No titles for {name}"));
        }
    }

    private static void RequireOutside(string? file, IEnumerable<string> folders)
    {
        if (file is null)
            return;
        foreach (var folder in folders)
            LibraryFolder.RequireOutside(file, Path.GetFullPath(folder), "result");
    }
}
