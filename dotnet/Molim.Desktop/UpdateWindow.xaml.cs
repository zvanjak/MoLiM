using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Molim.Processing;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>Changes many titles: a preview with ticks, then a question.</summary>
public partial class UpdateWindow : Window
{
    private bool _closing;

    public UpdateWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, _) =>
        {
            Update.Closed += (_, _) =>
            {
                if (!_closing)
                    Close();
            };
            static Visibility Shown(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
            FoundColumn.Visibility = Shown(Update.IsIds);
            RatingColumn.Visibility = Shown(Update.Kind != UpdateKind.Prefixes);
            VotesColumn.Visibility = Shown(Update.IsRefresh);
            InputBindings.Add(new KeyBinding(Update.AnalyzeCommand, Key.F2, ModifierKeys.None));
            Update.PropertyChanged += (_, e) =>
            {
                // The answer that changes nothing has the focus.
                if (e.PropertyName == nameof(UpdateViewModel.IsAsking))
                    Dispatcher.InvokeAsync(() => (Update.IsAsking ? BackButton : CloseButton).Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
            };
        };
        Loaded += (_, _) => (Update.IsLookup ? LookUpButton : CloseButton).Focus();
        Closing += (_, e) =>
        {
            // Not while files are being changed.
            if (Update.IsApplying)
            {
                e.Cancel = true;
                return;
            }
            _closing = true;
            Update.CloseCommand.Execute(null);
        };
    }

    private UpdateViewModel Update => (UpdateViewModel)DataContext;

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Update.SelectedRow is { } row)
        {
            e.Handled = true;
            if (row.CanTick)
                row.IsTicked = !row.IsTicked;
        }
        else if (e.Key == Key.Enter)
        {
            // Otherwise Enter goes to the next line.
            e.Handled = true;
            Analyze();
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && MainWindow.RowOf(e.OriginalSource) is not null)
            Analyze();
    }

    private void Analyze()
    {
        if (Update.AnalyzeCommand.CanExecute(null))
            Update.AnalyzeCommand.Execute(null);
    }
}
