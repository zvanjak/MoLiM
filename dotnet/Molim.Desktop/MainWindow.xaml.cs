using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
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
            {
                main.PropertyChanged += OnMainChanged;
                BindKeys();
            }
        };
    }

    private MainViewModel Main => (MainViewModel)DataContext;

    /// <summary>The keys of the screen that is shown, and those for both.</summary>
    private void BindKeys()
    {
        InputBindings.Clear();
        void Bind(ICommand command, Key key, ModifierKeys modifiers = ModifierKeys.None, object? parameter = null) =>
            InputBindings.Add(new KeyBinding(command, key, modifiers) { CommandParameter = parameter });

        foreach (var (screen, key) in new[] { Key.D1, Key.D2 }.Index())
            Bind(new RelayCommand(() => GoTo(screen)), key, ModifierKeys.Control);
        if (Main.IsStatistics)
        {
            Bind(Main.Statistics.UpdateCommand, Key.F5);
            return;
        }
        Bind(Main.RefreshCommand, Key.F5);
        Bind(Main.AnalyzeCommand, Key.F2);
        Bind(Main.UndoCommand, Key.Z, ModifierKeys.Control);
        Bind(Main.AddSourceCommand, Key.O, ModifierKeys.Control);
    }

    private void GoTo(int screen)
    {
        Main.Screen = screen;
        UpdateLayout();
        if (screen == 0)
            (ItemList.SelectedItem is null ? SourceList : (UIElement)ItemList).Focus();
        else if (PageList.ItemContainerGenerator.ContainerFromItem(Main.Statistics.Page) is ListBoxItem page)
            page.Focus();
    }

    /// <summary>The view model puts a new list in place of the old one, and the grid would jump to its top.</summary>
    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Screen))
            BindKeys();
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
        if (RowOf(e.OriginalSource) is { IsSelected: false } row)
        {
            // Only this one, and not the others that were selected before.
            ItemList.SelectedItem = row.Item;
            FocusSelected();
        }
    }

    private void OnListSelection(object sender, SelectionChangedEventArgs e) => Main.SelectedItems = [.. ItemList.SelectedItems.OfType<ItemRow>()];

    private void OnAbout(object sender, RoutedEventArgs e) => new AboutWindow { DataContext = Main, Owner = this }.ShowDialog();

    private void OnUpdateMenu(object sender, RoutedEventArgs e)
    {
        var menu = UpdateButton.ContextMenu!;
        (menu.PlacementTarget, menu.Placement, menu.DataContext) = (UpdateButton, System.Windows.Controls.Primitives.PlacementMode.Bottom, Main);
        menu.IsOpen = true;
    }

    internal static DataGridRow? RowOf(object source)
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
