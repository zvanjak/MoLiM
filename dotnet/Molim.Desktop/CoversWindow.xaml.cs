using System.Windows;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>Shows how getting many covers goes.</summary>
public partial class CoversWindow : Window
{
    private bool _closing;

    public CoversWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, _) => ((CoversViewModel)DataContext).Closed += (_, _) =>
        {
            if (!_closing)
                Close();
        };
        Closing += (_, _) =>
        {
            // Closing the window ends it too.
            _closing = true;
            ((CoversViewModel)DataContext).CloseCommand.Execute(null);
        };
    }
}
