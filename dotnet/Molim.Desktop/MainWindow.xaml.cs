using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Molim.ViewModels;

namespace Molim.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is MainViewModel main)
                main.PropertyChanged += OnMainChanged;
        };
    }

    private MainViewModel Main => (MainViewModel)DataContext;

    /// <summary>The view model puts a new list in place of the old one, and the grid would jump to its top.</summary>
    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Items))
            return;
        var place = Find<ScrollViewer>(ItemList)?.VerticalOffset ?? 0;
        var focused = ItemList.IsKeyboardFocusWithin;
        Dispatcher.InvokeAsync(() =>
        {
            Find<ScrollViewer>(ItemList)?.ScrollToVerticalOffset(place);
            if (ItemList.SelectedItem is not { } selected)
                return;
            ItemList.ScrollIntoView(selected);
            if (focused)
                FocusSelected();
        }, DispatcherPriority.Loaded);
    }

    private void FocusSelected()
    {
        ItemList.CurrentCell = new DataGridCellInfo(ItemList.SelectedItem, ItemList.Columns[0]);
        ItemList.UpdateLayout();
        if (ItemList.ItemContainerGenerator.ContainerFromItem(ItemList.SelectedItem) is DataGridRow row)
            Find<DataGridCell>(row)?.Focus();
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        Main.SortBy(Enum.Parse<SortColumn>(e.Column.SortMemberPath));
        foreach (var column in ItemList.Columns)
            column.SortDirection = column != e.Column ? null : Main.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        // Otherwise Enter goes to the next line.
        e.Handled = true;
        if (Main.AnalyzeCommand.CanExecute(null))
            Main.AnalyzeCommand.Execute(null);
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || RowOf(e.OriginalSource) is null)
            return;
        if (Main.AnalyzeCommand.CanExecute(null))
            Main.AnalyzeCommand.Execute(null);
        else if (Main.AddAsSourceCommand.CanExecute(null))
            Main.AddAsSourceCommand.Execute(null);
    }

    /// <summary>The menu is about the line under the mouse.</summary>
    private void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { } row)
        {
            row.IsSelected = true;
            FocusSelected();
        }
    }

    private static DataGridRow? RowOf(object source)
    {
        var element = source as DependencyObject;
        while (element is not null and not DataGridRow)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as DataGridRow;
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } found || (found = Find<T>(child)) is not null)
                return found;
        }
        return null;
    }
}
