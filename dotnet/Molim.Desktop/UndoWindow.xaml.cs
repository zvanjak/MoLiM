using System.Windows;
using Molim.ViewModels;

namespace Molim.Desktop;

public partial class UndoWindow : Window
{
    private bool _closing;

    public UndoWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, _) => Undo.Closed += (_, _) =>
        {
            if (!_closing)
                Close();
        };
        Loaded += (_, _) =>
        {
            ChangeList.ScrollIntoView(ChangeList.SelectedItem);
            CancelButton.Focus();
        };
        Closing += (_, e) =>
        {
            // Not while files are being changed.
            if (Undo.IsApplying)
                e.Cancel = true;
            else
                _closing = true;
        };
    }

    private UndoViewModel Undo => (UndoViewModel)DataContext;
}
