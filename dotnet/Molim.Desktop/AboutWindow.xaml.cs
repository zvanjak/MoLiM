using System.Windows;
using System.Windows.Navigation;

namespace Molim.Desktop;

/// <summary>The version, and the notice that TMDB asks for.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
    }

    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        new DesktopServices(this).OpenLink(e.Uri);
    }
}
