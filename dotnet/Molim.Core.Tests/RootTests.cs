using Xunit;
using Molim.Core;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;
using Molim.ViewModels;

namespace Molim.Core.Tests;

/// <summary>A whole drive as the library. The drive is a folder for temporary files that the code takes for a root; no test names a real one.</summary>
public sealed class RootTests : IDisposable
{
    private const string Heat = "__Heat  (1995) IMDB-8.3";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly FakeLookup _lookup = new();

    private string Drive => Path.Combine(_root, "drive");
    private string Logs => Path.Combine(_root, "logs");

    public RootTests()
    {
        Directory.CreateDirectory(Drive);
        Roots.ForTest.Value = new() { Root = Drive };
    }

    public void Dispose()
    {
        Roots.ForTest.Value = null;
        Directory.Delete(_root, recursive: true);
    }

    private void Put(string path, string text = "video")
    {
        path = Path.Combine(Drive, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string[] Tree() => [.. Directory.EnumerateFileSystemEntries(Drive, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(Drive, p).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private string NewLog()
    {
        Thread.Sleep(2);
        return Path.Combine(Logs, PlanApplier.LogName(LibraryKind.Movies, DateTimeOffset.Now));
    }

    private async Task<ProcessingPlan> PlanOneAsync(string name, string title = "Heat", int year = 1995) =>
        (await new LibraryPlanner(_lookup).PlanOneAsync(LibraryKind.Movies, Drive, name, title, year)).Plan;

    private RecordedChange Change() => ChangeHistory.Read(Logs)[0];

    // ----------------------------------------------------------------------- //
    // Analyze and Undo

    [Fact]
    public async Task A_loose_film_with_subtitles_gets_its_folder_and_Undo_puts_it_back()
    {
        Put("Heat.1995.1080p.mkv");
        Put("Heat.1995.1080p.srt", "subtitles");
        Put("Other.2001.mkv");
        var before = Tree();
        var result = Assert.Single(PlanApplier.Apply(await PlanOneAsync("Heat.1995.1080p"), NewLog()));
        Assert.Equal((ApplyOutcome.Done, null), (result.Outcome, result.Message));
        var folder = Assert.Single(Directory.GetDirectories(Drive));
        Assert.Contains("Heat  (1995) IMDB-", folder);
        Assert.Equal(3, Directory.GetFiles(folder).Length);
        Assert.True(File.Exists(Path.Combine(Drive, "Other.2001.mkv")));
        Assert.Equal(Drive, Change().Root);

        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.Equal(before, Tree());
        Assert.True(Change().IsUndone);
    }

    [Fact]
    public async Task A_folder_is_renamed_and_put_back()
    {
        Put("Heat.1995/a.mkv");
        var before = Tree();
        Assert.Equal(ApplyOutcome.Done, PlanApplier.Apply(await PlanOneAsync("Heat.1995"), NewLog()).Single().Outcome);
        Assert.False(Directory.Exists(Path.Combine(Drive, "Heat.1995")));
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task The_log_may_be_on_the_same_drive_but_not_among_the_titles()
    {
        Put("Heat.1995/a.mkv");
        Put(Heat + "/a.mkv");
        var plan = await PlanOneAsync("Heat.1995");
        foreach (var log in new[] { "x.jsonl", "Heat.1995/x.jsonl", Heat + "/x.jsonl" })
            Assert.Contains("outside", Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, Path.Combine(Drive, log))).Message);
        Assert.Equal(ApplyOutcome.Done, PlanApplier.Apply(plan, Path.Combine(Drive, "MoLiM", "logs", "x.jsonl")).Single().Outcome);
    }

    // ----------------------------------------------------------------------- //
    // What is protected

    [Theory]
    [InlineData("$RECYCLE.BIN", true), InlineData("System Volume Information", true), InlineData("windows", true), InlineData("Program Files (x86)", true), InlineData("Users", true)]
    [InlineData("@eaDir", true), InlineData("#recycle", true), InlineData(".Trash", true), InlineData(".Trash-1000", true), InlineData("Recovery", true)]
    [InlineData("Windows.2019.1080p", false), InlineData("Recovery.2021.mkv", false), InlineData("The Users", false), InlineData("$9.99.2008", false), InlineData("Boot", false)]
    public void Only_the_exact_names_are_system_folders(string name, bool isSystem) => Assert.Equal(isSystem, Roots.IsSystemName(name));

    [Fact]
    public async Task System_and_hidden_folders_are_not_offered_scanned_imported_or_changed()
    {
        Put("Windows/Heat.1995.mkv");
        Put($"$RECYCLE.BIN/{Heat}/Film data - Heat (1995).txt");
        Put("@eaDir/Heat.1995/a.mkv");
        Put("secret/Heat.1995/a.mkv");
        Put("Windows.2019.1080p/a.mkv");
        Put("Films/Windows/a.mkv");
        if (OperatingSystem.IsWindows())
            File.SetAttributes(Path.Combine(Drive, "secret"), FileAttributes.Hidden | FileAttributes.Directory);
        else
            Directory.Delete(Path.Combine(Drive, "secret"), recursive: true);

        Assert.Equal(["Films", "Windows.2019.1080p"], LibraryContents.Read(Drive).Select(i => i.Name));
        // Elsewhere these are ordinary names.
        Assert.Equal("Windows", Assert.Single(LibraryContents.Read(Path.Combine(Drive, "Films"))).Name);
        Assert.Empty(LibraryScan.Run([Drive]).TitleFolders);
        using (var store = new LibraryStore(Path.Combine(_root, "library.db")))
            Assert.Equal(0, LibraryImport.Run(store, [Drive]).Files);

        var all = await new LibraryPlanner(_lookup).PlanAsync(LibraryKind.Movies, Drive);
        Assert.Equal(["Films", "Windows.2019.1080p"], all.Folders.Select(f => f.Name));
        await Assert.ThrowsAsync<ProcessingException>(() => PlanOneAsync("Windows"));

        var before = Tree();
        var plan = await PlanOneAsync("Windows.2019.1080p");
        var damaged = plan with { Folders = [plan.Folders[0] with { Name = "Windows" }] };
        Assert.Contains("belongs to Windows", Assert.Throws<ProcessingException>(() => PlanApplier.Apply(damaged, NewLog())).Message);
        var update = new UpdatePlan { Kind = UpdateKind.Prefixes, Root = Drive, CreatedAt = default, Titles = [new() { Folder = @"Windows\" + Heat, Status = UpdateStatus.Ready, NewName = "x" }] };
        Assert.Contains("belongs to Windows", Assert.Throws<ProcessingException>(() => PlanApplier.Apply(update, NewLog())).Message);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task The_drive_of_Windows_is_refused_with_the_reason()
    {
        Put("Heat.1995/a.mkv");
        Put(Heat.Replace("__", "") + "/a.mkv");
        var plan = await PlanOneAsync("Heat.1995");
        Roots.ForTest.Value = new() { Root = Drive, IsWindows = true };
        await Assert.ThrowsAsync<ProcessingException>(() => PlanOneAsync("Heat.1995"));
        Assert.Contains("Windows is installed", Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, NewLog())).Message);
        Assert.Contains("Windows is installed", Assert.Throws<ProcessingException>(() => UpdateScope.In(UpdateKind.Prefixes, Drive)).Message);
        // The same drive under another letter or as a share.
        Roots.ForTest.Value = new() { Root = Drive };
        Directory.CreateDirectory(Path.Combine(Drive, "Windows", "System32"));
        Assert.Contains("Windows is installed", Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, NewLog())).Message);
        // A folder in it is an ordinary one.
        Put("Films/Heat.1995/a.mkv");
        Assert.NotNull(await new LibraryPlanner(_lookup).PlanAsync(LibraryKind.Movies, Path.Combine(Drive, "Films")));
    }

    [Fact]
    public void A_plan_or_a_log_cannot_name_the_root_itself()
    {
        foreach (var name in new[] { "", ".", ".." })
        {
            var update = new UpdatePlan { Kind = UpdateKind.Prefixes, Root = Drive, CreatedAt = default, Titles = [new() { Folder = name, Status = UpdateStatus.Ready, NewName = "x" }] };
            Assert.Throws<ProcessingException>(() => PlanApplier.Apply(update, NewLog()));
        }
        if (!OperatingSystem.IsWindows())
            return;
        // Only read, with a share that cannot exist.
        Directory.CreateDirectory(Logs);
        File.WriteAllText(Path.Combine(Logs, "movies-1.jsonl"), """{"id":1,"time":"2026-12-26T10:00:00Z","action":"rename","from":"\\\\molim.invalid\\share","to":"\\\\molim.invalid\\other"}""" + "\n");
        Assert.Empty(ChangeHistory.Read(Logs));
    }

    // ----------------------------------------------------------------------- //
    // Update titles

    [Fact]
    public async Task Titles_in_a_root_and_in_its_groups_are_updated_and_the_rest_is_left_alone()
    {
        Put("Heat  (1995) IMDB-8.3/a.mkv");
        Put("Actors/Heat  (1995) IMDB-8.3/a.mkv");
        Put("Holiday photos/a.jpg");
        Put("Ronin.1998/a.mkv");
        var before = Tree();
        var request = UpdateScope.In(UpdateKind.Prefixes, Drive);
        Assert.Equal(2, request.Titles.Count);
        var plan = await new UpdatePlanner(_ => _lookup).PlanAsync(request);
        Assert.All(PlanApplier.Apply(plan, NewLog()), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
        Assert.True(Directory.Exists(Path.Combine(Drive, Heat)));
        Assert.True(Directory.Exists(Path.Combine(Drive, "Actors", Heat)));
        Assert.True(Directory.Exists(Path.Combine(Drive, "Ronin.1998")));
        Assert.All(ChangeUndoer.UndoAll(ChangeUndoer.PrepareAll(Change().LogPath)), r => Assert.Null(r.Problem));
        Assert.Equal(before, Tree());
    }

    [Theory]
    [InlineData(@"Q:\", @"Q:\Heat", true), InlineData(@"Q:\", @"q:\a\b", true), InlineData(@"Q:\", @"R:\a", false)]
    [InlineData(@"\\server\share", @"\\server\share\Heat", true), InlineData(@"\\server\share", @"\\server\share2\Heat", false), InlineData(@"Q:\Films", @"Q:\Films2", false)]
    public void Knows_what_is_inside(string folder, string path, bool inside) => Assert.Equal(inside, Roots.IsInside(path, folder));

    /// <summary>A real root ends with a separator, which the pretended one does not. Only texts: nothing on a disk is read but the log.</summary>
    [Theory]
    [InlineData(@"Q:\"), InlineData(@"\\molim.invalid\share")]
    public void The_paths_of_a_real_root_are_put_together_right(string root)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var title = Path.Combine(root, "Heat.1995");
        Assert.Equal(root, Path.GetDirectoryName(title));
        Assert.Equal("Heat.1995", Path.GetRelativePath(root, title));
        Assert.True(LibraryFolder.IsInLibrary(Path.Combine(root, "x.jsonl"), root));
        Assert.True(LibraryFolder.IsInLibrary(Path.Combine(root, "Actors", Heat, "x.jsonl"), root));
        Assert.False(LibraryFolder.IsInLibrary(Path.Combine(root, "logs", "x.jsonl"), root));
        Assert.Throws<ProcessingException>(() => LibraryFolder.RequireNoSystem(root, ["Windows"]));

        string Json(string path) => path.Replace(@"\", @"\\");
        Directory.CreateDirectory(Logs);
        File.WriteAllText(Path.Combine(Logs, "movies-1.jsonl"), $$"""{"id":1,"time":"2026-12-26T10:00:00Z","action":"rename","from":"{{Json(title)}}","to":"{{Json(Path.Combine(root, Heat))}}"}""" + "\n");
        Assert.Equal((root, "Heat.1995", Heat), (Change().Root, Change().OldName, Change().NewName));
    }

    // ----------------------------------------------------------------------- //
    // A drive that goes away

    /// <summary>The time is asked right before each change, so that the drive can go away at an exact step.</summary>
    private sealed class LosingTime(int step, Action lose) : TimeProvider
    {
        private int _asked;

        public override DateTimeOffset GetUtcNow()
        {
            if (++_asked == step)
                lose();
            return base.GetUtcNow();
        }
    }

    private void Lose() => Directory.Move(Drive, Drive + " away");

    private void Connect() => Directory.Move(Drive + " away", Drive);

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5)]
    public async Task A_lost_drive_stops_the_run_and_Undo_finds_out_how_far_it_came(int step)
    {
        // The steps: make the folder, move two files, write the text file, rename.
        Put("Heat.1995.mkv");
        Put("Heat.1995.srt", "subtitles");
        Put("Ronin.1998.mkv");
        var before = Tree();
        var plan = await new LibraryPlanner(_lookup).PlanAsync(LibraryKind.Movies, Drive);
        Assert.Equal(2, plan.Folders.Count(f => f.ChangesSomething));
        var results = new List<AppliedFolder>();
        var lost = Assert.Throws<LibraryLostException>(() => PlanApplier.Apply(plan, NewLog(), results.Add, new LosingTime(step, Lose)));
        Assert.Contains("connection", lost.Message);
        Assert.Equal(ApplyOutcome.Failed, Assert.Single(results).Outcome);
        if (step == 1)
        {
            // Nothing was done to the title yet.
            Assert.Empty(ChangeHistory.Read(Logs));
            Connect();
            Assert.Equal(before, Tree());
            return;
        }
        Assert.Contains("not connected", Assert.Throws<ProcessingException>(() => ChangeUndoer.Prepare(Change())).Message);

        Connect();
        var change = Change();
        Assert.False(change.IsUndone);
        ChangeUndoer.Undo(ChangeUndoer.Prepare(change));
        Assert.Equal(before, Tree());
        Assert.DoesNotContain(ChangeHistory.Read(Logs), c => !c.IsUndone);
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public async Task A_drive_lost_during_Undo_can_be_undone_later(int step)
    {
        Put("Heat.1995.mkv");
        var before = Tree();
        PlanApplier.Apply(await PlanOneAsync("Heat.1995"), NewLog());
        var run = ChangeUndoer.PrepareAll(Change().LogPath);
        var result = Assert.Single(ChangeUndoer.UndoAll(run, time: new LosingTime(step, Lose)));
        Assert.Contains("connection", result.Problem);
        Connect();
        if (ChangeHistory.Read(Logs).FirstOrDefault(c => !c.IsUndone) is { } open)
            ChangeUndoer.Undo(ChangeUndoer.Prepare(open));
        Assert.Equal(before.Where(p => p.EndsWith(".mkv", StringComparison.Ordinal)), Tree().Where(p => p.EndsWith(".mkv", StringComparison.Ordinal)));
        Assert.DoesNotContain(ChangeHistory.Read(Logs), c => !c.IsUndone);
    }

    [Fact]
    public async Task A_drive_lost_during_the_lookups_ends_them()
    {
        Put("Heat  (1995) IMDB-8.3/a.mkv");
        Put("Ronin  (1998) IMDB-7.3/a.mkv");
        var request = UpdateScope.In(UpdateKind.Ids, Drive);
        Lose();
        await Assert.ThrowsAsync<ProcessingException>(() => new UpdatePlanner(_ => _lookup) { Pace = TimeSpan.Zero }.PlanAsync(request));
        Connect();
        await Assert.ThrowsAsync<LibraryLostException>(() => new UpdatePlanner(_ =>
        {
            Lose();
            return _lookup;
        }) { Pace = TimeSpan.Zero }.PlanAsync(request));
        Connect();
    }

    // ----------------------------------------------------------------------- //
    // One place under two names

    private Roots.Pretend Mapped(string share) => new() { Root = Drive, Shares = { [Drive] = share } };

    [Fact]
    public void A_mapped_drive_and_its_share_are_one_place()
    {
        Roots.ForTest.Value = Mapped(@"\\nas\video");
        Assert.True(Roots.IsSame(Drive, @"\\NAS\video\"));
        Assert.Equal(@"\\nas\video\Films", Roots.Real(Path.Combine(Drive, "Films")));
        Assert.False(Roots.IsSame(Drive, @"\\nas\music"));
        Assert.True(Roots.MayBeSame(Drive, @"\\192.0.2.7\video"));
        Assert.False(Roots.MayBeSame(Drive, @"\\nas\video"));
        Assert.False(Roots.MayBeSame(Drive, @"\\192.0.2.7\music"));
    }

    [Fact]
    public async Task Undo_refuses_when_the_letter_belongs_to_another_share()
    {
        Roots.ForTest.Value = Mapped(@"\\nas\video");
        Put("Heat.1995/a.mkv");
        PlanApplier.Apply(await PlanOneAsync("Heat.1995"), NewLog());
        var after = Tree();
        foreach (var other in new[] { Mapped(@"\\nas\backup"), Mapped(@"\\192.0.2.7\video"), new() { Root = Drive } })
        {
            Roots.ForTest.Value = other;
            Assert.Contains("cannot tell", Assert.Throws<ProcessingException>(() => ChangeUndoer.Prepare(Change())).Message);
            Assert.Contains("cannot tell", Assert.Single(ChangeUndoer.PrepareAll(Change().LogPath).Problems).Reason);
        }
        Assert.Equal(after, Tree());
        Roots.ForTest.Value = Mapped(@"\\NAS\Video");
        ChangeUndoer.Undo(ChangeUndoer.Prepare(Change()));
        Assert.True(Directory.Exists(Path.Combine(Drive, "Heat.1995")));
    }

    [Fact]
    public async Task One_place_under_two_names_is_read_once()
    {
        var data = (await _lookup.FindMovieAsync("Heat", 1995))!;
        var name = FolderNames.ForMovie(data).TrimEnd();
        Directory.CreateDirectory(Path.Combine(Drive, name));
        TitleFiles.WriteMovie(data, Drive, name, new DateOnly(2026, 1, 1));
        // Another name for the drive, made with a copy: with the pretended share both are one place.
        var twin = Path.Combine(_root, "twin");
        Directory.CreateDirectory(Path.Combine(twin, name));
        TitleFiles.WriteMovie(data, twin, name, new DateOnly(2026, 1, 1));
        var library = new LibraryData(Path.Combine(_root, "data"));

        library.Update(new(), [Drive, twin], _ => { }, default);
        Assert.Equal(2, Assert.Single(library.ReadTitles()).Folders.Count);

        Roots.ForTest.Value = new() { Root = Drive, Shares = { [Drive] = @"\\nas\video", [twin] = @"\\nas\video" } };
        var result = library.Update(library.LoadState(), [Drive, twin], _ => { }, default);
        Assert.Contains(result.Problems, p => p.Contains("is the same place as", StringComparison.Ordinal));
        Assert.Single(Assert.Single(library.ReadTitles()).Folders);

        Roots.ForTest.Value = new() { Root = Drive, Shares = { [Drive] = @"\\nas\video", [twin] = @"\\192.0.2.7\video" } };
        Assert.Contains(library.Update(result.State, [Drive, twin], _ => { }, default).Problems, p => p.Contains("cannot tell", StringComparison.Ordinal));
    }
}
