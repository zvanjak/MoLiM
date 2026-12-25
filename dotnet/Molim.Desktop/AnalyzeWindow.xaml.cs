using System.Windows;
using Molim.ViewModels;

namespace Molim.Desktop;

public partial class AnalyzeWindow : Window
{
    private bool _closing;

    public AnalyzeWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, _) => Analyze.Closed += (_, _) =>
        {
            if (!_closing)
                Close();
        };
        Loaded += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
            if (Analyze.LookUpCommand.CanExecute(null))
                Analyze.LookUpCommand.Execute(null);
        };
        Closing += (_, e) =>
        {
            // The cross of the window is the same as Cancel, and waits while files are being changed.
            if (Analyze.IsApplying)
            {
                e.Cancel = true;
                return;
            }
            _closing = true;
            if (Analyze.CloseCommand.CanExecute(null))
                Analyze.CloseCommand.Execute(null);
        };
    }

    private AnalyzeViewModel Analyze => (AnalyzeViewModel)DataContext;
}
