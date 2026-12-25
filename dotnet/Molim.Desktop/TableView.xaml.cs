using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>A table of the statistics. Enter or a double click opens the title of the line.</summary>
public partial class TableView : UserControl
{
    public TableView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => MakeColumns();
    }

    private TableViewModel? Table => DataContext as TableViewModel;

    private void MakeColumns()
    {
        Lines.Columns.Clear();
        if (Table is not { } table)
            return;
        foreach (var (i, column) in table.Columns.Index())
        {
            var binding = new Binding(string.Create(CultureInfo.InvariantCulture, $"Cells[{i}]")) { Mode = BindingMode.OneTime };
            var text = new Style(typeof(TextBlock));
            text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            if (column.IsShare)
                text.Setters.Add(new Setter(ToolTipProperty, new Binding(string.Create(CultureInfo.InvariantCulture, $"Hints[{i}]")) { Mode = BindingMode.OneTime }));
            var header = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (Style)FindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)));
            if (column.IsRight)
            {
                text.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right));
                header.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
            }
            Lines.Columns.Add(new DataGridTextColumn
            {
                Header = column.Header, SortMemberPath = column.Name, Binding = binding, ElementStyle = text, HeaderStyle = header,
                Width = new DataGridLength(column.Width, column.IsShare ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel), MinWidth = column.IsShare ? 80 : 20,
            });
        }
        ShowSort();
    }

    private void ShowSort()
    {
        foreach (var column in Lines.Columns)
            column.SortDirection = column.SortMemberPath != Table!.SortedBy ? null : Table.IsDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (Table?.Table is null)
            return;
        Table.SortBy(e.Column.SortMemberPath);
        ShowSort();
        if (Lines.SelectedItem is { } selected)
            Lines.ScrollIntoView(selected);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        // Otherwise Enter goes to the next line.
        e.Handled = true;
        Open();
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && MainWindow.RowOf(e.OriginalSource) is not null)
            Open();
    }

    private void Open()
    {
        if (Table?.OpenCommand.CanExecute(null) == true)
            Table.OpenCommand.Execute(null);
    }
}
