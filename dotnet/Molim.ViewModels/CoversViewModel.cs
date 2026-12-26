using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>Gets the covers that are missing for many titles. It starts by itself, because it changes nothing in the library.</summary>
public sealed partial class CoversViewModel : ObservableObject
{
    private readonly Func<CancellationToken, UpdateRequest> _scope;
    private readonly CoverService _covers;
    private readonly CancellationTokenSource _stop = new();

    /// <param name="scope">Lists the titles; runs in the background.</param>
    internal CoversViewModel(string scopeText, Func<CancellationToken, UpdateRequest> scope, CoverService covers)
    {
        (ScopeText, _scope, _covers) = (scopeText, scope, covers);
        Pending = RunAsync();
    }

    /// <summary>The dialog should close.</summary>
    public event EventHandler? Closed;

    /// <summary>"All titles in Films"</summary>
    public string ScopeText { get; }

    internal Task Pending { get; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    [ObservableProperty]
    public partial int ProgressDone { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCounting))]
    public partial int ProgressTotal { get; private set; }

    public bool IsCounting => ProgressTotal == 0;

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial string? Done { get; private set; }

    private async Task RunAsync()
    {
        (IsBusy, Progress) = (true, "Reading the text files…");
        var stop = _stop.Token;
        var progress = new Progress<int>(n => (ProgressDone, Progress) = (n, $"{Number(n)} of {Number(ProgressTotal)}"));
        try
        {
            var (titles, withoutId, missing) = await Task.Run(() =>
            {
                var scope = _scope(stop);
                var ids = new List<(string, bool, CoverPlace)>();
                var without = 0;
                foreach (var folder in scope.Titles)
                {
                    stop.ThrowIfCancellationRequested();
                    if (CoverService.IdOf(folder) is { } id)
                        ids.Add((id.ImdbId, id.IsSeries, new(scope.Root, folder)));
                    else if (!CoverFile.Exists(folder))
                        without++;
                }
                return (scope.Titles.Count, without, _covers.Missing(ids, cancel: stop));
            }, stop);
            ProgressTotal = missing.Count;
            Progress = $"0 of {Number(missing.Count)}";
            var run = await Task.Run(() => _covers.FetchAllAsync(missing, ((IProgress<int>)progress).Report, stop), CancellationToken.None);
            Problem = run.Problem;
            string[] parts =
            [
                titles == 0 ? "There are no titles here." : missing.Count == 0 ? withoutId == 0 ? "No cover is missing." : "" : $"{Number(run.Saved + run.Copied)} {(run.Saved + run.Copied == 1 ? "cover" : "covers")} saved.",
                run.Copied > 0 ? $"{Number(run.Copied)} of them {(run.Copied == 1 ? "was" : "were")} in MoLiM's database already." : "",
                run.NotInFolder > 0 ? $"For {UpdateViewModel.Titles(run.NotInFolder)} the folder could not be written, so the cover is only in MoLiM's database." : "",
                run.None > 0 ? $"TMDb has none for {UpdateViewModel.Titles(run.None)}." : "",
                run.Failed > 0 ? $"{UpdateViewModel.Titles(run.Failed)} did not work this time." : "",
                run.NotAsked > 0 ? $"{UpdateViewModel.Titles(run.NotAsked)} {(run.NotAsked == 1 ? "is" : "are")} left for another time." : "",
                withoutId > 0 ? $"{UpdateViewModel.Titles(withoutId)} {(withoutId == 1 ? "has" : "have")} no IMDb id. Find missing IMDb ids first." : "",
            ];
            Done = string.Join(" ", parts.Where(p => p.Length > 0));
        }
        catch (OperationCanceledException)
        {
            Done = "It was stopped.";
        }
        catch (Exception e) when (e is ProcessingException or Store.StoreException)
        {
            Problem = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _stop.Cancel();
        Progress = "Stopping…";
    }

    [RelayCommand]
    private void Close()
    {
        _stop.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private static string Number(int count) => count.ToString("N0", CultureInfo.CurrentCulture);
}
