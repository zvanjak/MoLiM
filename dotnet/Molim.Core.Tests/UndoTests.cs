using System.Text.Json.Nodes;
using Molim.Processing;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Undo from the logs, with made-up libraries in temporary folders.</summary>
public sealed class UndoTests : IDisposable
{
    private const string Heat = "__Heat  (1995) IMDB-8.7 Action,  CAST - Keanu Reeves,";
    private const string HeatFile = "Film data - Heat (1995).txt";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;

    private string Films => Path.Combine(_root, "Films");
    private string Data => Path.Combine(_root, "data");
    private string Logs => Path.Combine(Data, "logs");

    public UndoTests() => Directory.CreateDirectory(Films);

    public void Dispose() => TestFolder.Delete(_root);

    private string Put(string path, string text = "video")
    {
        var full = Path.Combine(Films, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    /// <summary>Every folder, and every file with its content.</summary>
    private string[] Tree() => [.. Directory.EnumerateFileSystemEntries(Films, "*", SearchOption.AllDirectories)
        .Select(p => $"{Path.GetRelativePath(Films, p)}|{(File.Exists(p) ? File.ReadAllText(p) : "")}").Order(StringComparer.Ordinal)];

    private async Task ApplyAsync(LibraryKind kind = LibraryKind.Movies)
    {
        var plan = await new LibraryPlanner(new FakeLookup()).PlanAsync(kind, Films);
        var log = Path.Combine(Logs, PlanApplier.LogName(kind, DateTimeOffset.Now));
        Assert.All(PlanApplier.Apply(plan, log), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
        Thread.Sleep(2); // The next log needs another name.
    }

    private RecordedChange Change(string title = "Heat") => ChangeHistory.Read(Logs).First(c => c.Title == title);

    /// <summary>The log as MoLiM wrote it before undo existed.</summary>
    private void MakeLogOld()
    {
        var log = Directory.GetFiles(Logs).Single();
        File.WriteAllLines(log, File.ReadAllLines(log).Select(l =>
        {
            var line = JsonNode.Parse(l)!.AsObject();
            line.Remove("sha256");
            return line.ToJsonString();
        }));
    }

    [Fact]
    public async Task A_folder_is_as_it_was()
    {
        Put("Heat.1995.1080p/a.mkv");
        Put("Heat.1995.1080p/Subs/a.srt", "subtitle");
        var before = Tree();
        await ApplyAsync();
        var change = Change();
        Assert.Equal((Films, "Heat.1995.1080p", Heat, false), (change.Root, change.OldName, change.NewName, change.IsUndone));

        var applied = Tree();
        var plan = ChangeUndoer.Prepare(change);
        Assert.Equal(["Give the folder its old name: Heat.1995.1080p", $"Delete what MoLiM wrote: {HeatFile}"], plan.Steps);
        Assert.Empty(plan.Notes);
        Assert.Equal(applied, Tree());

        ChangeUndoer.Undo(plan);
        Assert.Equal(before, Tree());
        Assert.True(Change().IsUndone);

        // Only once, also with what was shown before.
        Assert.Contains("already undone", Assert.Throws<ProcessingException>(() => ChangeUndoer.Prepare(change)).Message);
        Assert.Contains("already undone", Assert.Throws<ProcessingException>(() => ChangeUndoer.Undo(plan)).Message);

        // Doing it again is a new change, which can be undone.
        await ApplyAsync();
        Assert.Equal([false, true], ChangeHistory.Read(Logs).Select(c => c.IsUndone));
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Loose_files_go_back_and_the_new_folder_goes()
    {
        Put("Heat.1995.mkv");
        Put("Heat.1995.srt", "Čuješ li?");
        var before = Tree();
        await ApplyAsync();
        var plan = ChangeUndoer.Prepare(Change());
        Assert.Equal(4, plan.Steps.Count);
        ChangeUndoer.Undo(plan);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Series_and_other_titles_of_the_same_run_are_separate()
    {
        Put("First Show/a.mkv");
        Put("Second Show/a.mkv");
        await ApplyAsync(LibraryKind.Series);
        Assert.Equal(2, ChangeHistory.Read(Logs).Count);
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change("First Show")));
        Assert.True(Directory.Exists(Path.Combine(Films, "First Show")));
        Assert.False(Directory.Exists(Path.Combine(Films, "Second Show")));
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change("Second Show")));
        Assert.Equal(["First Show/a.mkv|video", "First Show|", "Second Show/a.mkv|video", "Second Show|"], Tree().Select(l => l.Replace('\\', '/')));
    }

    [Fact]
    public async Task What_somebody_changed_or_added_stays()
    {
        Put("Heat.1995.mkv");
        await ApplyAsync();
        Put($"{Heat}/{HeatFile}", "my own notes");
        Put($"{Heat}/poster.jpg", "picture");
        var plan = ChangeUndoer.Prepare(Change());
        Assert.Contains("somebody changed it", plan.Notes[0]);
        Assert.Contains("stays", plan.Notes[1]);
        ChangeUndoer.Undo(plan);
        Assert.Equal(["Heat.1995.mkv|video", $"Heat.1995/{HeatFile}|my own notes", "Heat.1995/poster.jpg|picture", "Heat.1995|"], Tree().Select(l => l.Replace('\\', '/')));
        Assert.True(Change().IsUndone);
    }

    [Fact]
    public async Task An_older_log_undoes_the_name_and_keeps_the_text_file()
    {
        Put("Heat.1995/a.mkv");
        await ApplyAsync();
        MakeLogOld();
        var plan = ChangeUndoer.Prepare(Change());
        Assert.Contains("before MoLiM recorded what it wrote", Assert.Single(plan.Notes));
        ChangeUndoer.Undo(plan);
        Assert.True(File.Exists(Path.Combine(Films, "Heat.1995", HeatFile)));
        Assert.True(Change().IsUndone);
    }

    [Theory]
    [InlineData("gone", "gone or has another name")]
    [InlineData("renamed", "gone or has another name")]
    [InlineData("taken", "old name is taken")]
    [InlineData("file taken", "another file")]
    [InlineData("video gone", "no longer in the folder")]
    [InlineData("in use", "in use")]
    [InlineData("library gone", "does not exist")]
    public async Task What_stands_in_the_way_is_said_and_nothing_changes(string what, string message)
    {
        if (what == "in use" && !OperatingSystem.IsWindows())
            return;
        Put("Heat.1995.mkv");
        await ApplyAsync();
        var shown = ChangeUndoer.Prepare(Change());
        FileStream? open = null;
        switch (what)
        {
            case "gone": Directory.Delete(Path.Combine(Films, Heat), recursive: true); break;
            case "renamed": Directory.Move(Path.Combine(Films, Heat), Path.Combine(Films, "Heat")); break;
            case "taken": Directory.CreateDirectory(Path.Combine(Films, "Heat.1995")); break;
            case "file taken": Put("Heat.1995.mkv", "another video"); break;
            case "video gone": File.Delete(Path.Combine(Films, Heat, "Heat.1995.mkv")); break;
            case "in use": open = File.Open(Path.Combine(Films, Heat, "Heat.1995.mkv"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); break;
            case "library gone": Directory.Move(Films, Films + " moved"); break;
        }
        using (open)
        {
            var log = File.ReadAllText(shown.Change.LogPath);
            var before = what is "library gone" or "in use" ? [] : Tree();
            Assert.Contains(message, Assert.Throws<ProcessingException>(() => ChangeUndoer.Prepare(shown.Change)).Message);
            Assert.Contains(message, Assert.Throws<ProcessingException>(() => ChangeUndoer.Undo(shown)).Message);
            Assert.Equal(log, File.ReadAllText(shown.Change.LogPath));
            if (before.Length > 0)
                Assert.Equal(before, Tree());
            if (what == "in use")
                Assert.True(Directory.Exists(Path.Combine(Films, Heat)));
        }
        if (what == "library gone")
            Directory.Move(Films + " moved", Films);
    }

    [Fact]
    public async Task A_change_after_the_question_stops_it()
    {
        Put("Heat.1995/a.mkv");
        await ApplyAsync();
        var shown = ChangeUndoer.Prepare(Change());
        Put($"{Heat}/new.srt");
        var before = Tree();
        Assert.Contains("Look again", Assert.Throws<ProcessingException>(() => ChangeUndoer.Undo(shown)).Message);
        Assert.Equal(before, Tree());
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.True(File.Exists(Path.Combine(Films, "Heat.1995", "new.srt")));
    }

    [Fact]
    public async Task A_step_that_fails_puts_everything_back()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Put("Heat.1995.mkv");
        Put("Heat.1995.srt", "subtitle");
        await ApplyAsync();
        // Windows does not delete a read-only file, and that is the step after the rename and the moves.
        var text = Path.Combine(Films, Heat, HeatFile);
        File.SetAttributes(text, FileAttributes.ReadOnly);
        var before = Tree();
        Assert.Contains("everything is as it was before", Assert.Throws<ProcessingException>(() => ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()))).Message);
        Assert.Equal(before, Tree());
        Assert.False(Change().IsUndone);

        File.SetAttributes(text, FileAttributes.Normal);
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.Equal(["Heat.1995.mkv|video", "Heat.1995.srt|subtitle"], Tree());
        Assert.True(Change().IsUndone);
    }

    [Fact]
    public async Task An_undo_that_broke_off_can_be_finished()
    {
        Put("Heat.1995.mkv");
        await ApplyAsync();
        // As if the computer had stopped after the first step, in the middle of writing the next line.
        var log = Directory.GetFiles(Logs).Single();
        var rename = File.ReadAllLines(log).Select(l => JsonNode.Parse(l)!).Single(l => (string?)l["action"] == "rename");
        var line = new JsonObject
        {
            ["id"] = 9, ["time"] = (string)rename["time"]!, ["action"] = "rename", ["from"] = (string)rename["to"]!, ["to"] = (string)rename["from"]!, ["undoes"] = (int)rename["id"]!,
        };
        File.AppendAllText(log, line.ToJsonString() + "\n{\"id\":10,\"ti");
        Directory.Move(Path.Combine(Films, Heat), Path.Combine(Films, "Heat.1995"));

        var plan = ChangeUndoer.Prepare(Change());
        Assert.Equal("Heat.1995", plan.CurrentName);
        Assert.StartsWith("Move back", plan.Steps[0]);
        ChangeUndoer.Undo(plan);
        Assert.Equal(["Heat.1995.mkv|video"], Tree());
        Assert.True(Change().IsUndone);
    }

    [Theory]
    [InlineData("not a log\n"), InlineData("{}\n"), InlineData("[1]\n"), InlineData("")]
    [InlineData("""{"id":1,"time":"2026-12-25T18:00:00+01:00","action":"rename","from":"Heat.1995","to":"Heat"}""" + "\n")]
    [InlineData("""{"id":1,"time":"2026-12-25T18:00:00+01:00","action":"rename","from":"ROOT/A","to":"ROOT/../B"}""" + "\n")]
    [InlineData("""{"id":1,"time":"2026-12-25T18:00:00+01:00","action":"move","from":"ROOT/a.mkv","to":"ROOT/A/b.mkv"}""" + "\n")]
    [InlineData("""{"id":1,"time":"2026-12-25T18:00:00+01:00","action":"explode","from":"ROOT/A","to":"ROOT/B"}""" + "\n")]
    public async Task A_damaged_log_is_left_out(string text)
    {
        Put("Heat.1995/a.mkv");
        await ApplyAsync();
        File.WriteAllText(Path.Combine(Logs, "movies-20991231-000000-000.jsonl"), text.Replace("ROOT", Films.Replace(@"\", @"\\")).Replace("/", OperatingSystem.IsWindows() ? @"\\" : "/"));
        Assert.Equal("Heat", Assert.Single(ChangeHistory.Read(Logs)).Title);
    }

    [Fact]
    public async Task What_a_failed_run_put_back_is_no_change()
    {
        var path = Put("Heat.1995/a.mkv");
        var plan = await new LibraryPlanner(new FakeLookup()).PlanAsync(LibraryKind.Movies, Films);
        if (!OperatingSystem.IsWindows())
            return;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(ApplyOutcome.Failed, PlanApplier.Apply(plan, Path.Combine(Logs, "movies-1.jsonl")).Single().Outcome);
        Assert.Empty(ChangeHistory.Read(Logs));
    }

    // ----------------------------------------------------------------------- //
    // The window
    // ----------------------------------------------------------------------- //

    private async Task<(MainViewModel Main, Desktop Desktop)> MainAsync(params string[] sources)
    {
        new SettingsStore(Data).Save(new AppSettings { Sources = sources });
        var desktop = new Desktop();
        var main = new MainViewModel(Data, desktop, new NoLookups());
        await main.Pending;
        await main.PendingChanges;
        return (main, desktop);
    }

    [Fact]
    public async Task Going_quickly_through_the_changes_finds_no_file_in_use()
    {
        Put("Inception.2010/b.mkv");
        // Many, so that two looks at the same time would surely meet.
        for (var i = 0; i < 300; i++)
            Put($"Inception.2010/extra {i}.srt");
        await ApplyAsync();
        Put("Heat.1995/a.mkv");
        await ApplyAsync();
        var (main, desktop) = await MainAsync(Films);
        desktop.Undo = undo =>
        {
            // Each of them, because the one that ends last would hide it.
            var problems = new List<string>();
            undo.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(undo.Problem) && undo.Problem is { } problem)
                {
                    lock (problems)
                        problems.Add(problem);
                }
            };
            for (var i = 0; i < 40; i++)
            {
                var looks = new List<Task>();
                foreach (var change in new[] { 0, 1, 0, 1 })
                {
                    undo.Selected = undo.Changes[change];
                    looks.Add(undo.Pending);
                }
                Task.WhenAll(looks).GetAwaiter().GetResult();
            }
            Assert.Empty(problems);
        };
        await main.UndoCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task The_last_change_can_be_undone_after_a_restart()
    {
        var other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        Put("Inception.2010/b.mkv");
        await ApplyAsync();
        Put("Heat.1995/a.mkv");
        await ApplyAsync();

        var (main, desktop) = await MainAsync(other, Films);
        Assert.Contains("Heat", main.LastChangeText);
        // Only shown: nothing changes.
        var before = Tree();
        desktop.Undo = undo => undo.Pending.GetAwaiter().GetResult();
        await main.UndoCommand.ExecuteAsync(null);
        Assert.Equal(before, Tree());
        Assert.Null(main.Done);

        desktop.Undo = undo =>
        {
            undo.Pending.GetAwaiter().GetResult();
            Assert.Equal((Heat, "Heat.1995"), (undo.CurrentName, undo.OldName));
            Assert.Equal(["Heat", "Inception"], undo.Changes.Select(c => c.Title));
            undo.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        await main.UndoCommand.ExecuteAsync(null);
        Assert.Equal((Films, "Heat.1995"), (main.SelectedSource!.Path, main.SelectedItem!.Item.Name));
        Assert.Contains("Heat.1995", main.Done);
        Assert.Contains("Inception", main.LastChangeText);

        // The one that was undone is still in the list, and says why it cannot be undone again.
        desktop.Undo = undo =>
        {
            undo.Selected = undo.Changes[0];
            undo.Pending.GetAwaiter().GetResult();
            Assert.Equal("Undone", undo.Selected.Status);
            Assert.Contains("already undone", undo.Problem);
            Assert.False(undo.ApplyCommand.CanExecute(null));
            undo.Selected = undo.Changes[1];
            undo.Pending.GetAwaiter().GetResult();
            Assert.Null(undo.Problem);
            undo.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        await main.UndoCommand.ExecuteAsync(null);
        Assert.Null(main.LastChange);
        Assert.False(main.UndoCommand.CanExecute(null));
        Assert.Equal(2, main.Items.Count(r => r.IsUntitled));
    }

    [Fact]
    public async Task A_loose_file_is_selected_again()
    {
        Put("Heat.1995.mkv");
        await ApplyAsync();
        var (main, desktop) = await MainAsync(Films);
        desktop.Undo = undo =>
        {
            undo.Pending.GetAwaiter().GetResult();
            // Something is in the way, and then it is not.
            var other = Put("Heat.1995.mkv", "another video");
            undo.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.Contains("another file", undo.Problem);
            Assert.False(undo.ApplyCommand.CanExecute(null));
            File.Delete(other);
            undo.LookAgainCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            undo.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        await main.UndoCommand.ExecuteAsync(null);
        Assert.Equal(["Heat.1995.mkv"], main.SelectedItem!.Item.LooseFiles);
    }

    private sealed class Desktop : IDesktop
    {
        public Action<UndoViewModel> Undo { get; set; } = _ => { };

        public string? PickFile(string title, string filter) => null;
        public void OpenLink(Uri link) => Assert.Fail("no page was expected");
        public void ShowKeys(KeysViewModel keys) => Assert.Fail("no keys were expected");
        public string? PickNewFile(string title, string name) => null;
        public string? PickFolder(string title) => null;
        public void OpenFolder(string path) { }
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) => Assert.Fail("no lookup was expected");
        public void ShowCovers(CoversViewModel covers) => Assert.Fail("no covers were expected");
        public void ShowUndo(UndoViewModel undo) => Undo(undo);
        public void ShowUpdate(UpdateViewModel update) => Assert.Fail("no update was expected");
    }

    private sealed class NoLookups : ILookupSource
    {
        public Core.Lookup.ITitleLookup Create(Action<Core.Lookup.LookupException> failed) => new FakeLookup();
        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
    }
}
