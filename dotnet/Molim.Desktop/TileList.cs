using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Molim.Desktop;

/// <summary>A list whose items are tiles side by side. The arrow keys move in both directions.</summary>
internal sealed class TileList : ListBox
{
    private int _at = -1;

    internal TilePanel? Panel { get; set; }

    /// <summary>Shows the item and gives it the keyboard.</summary>
    public void FocusItem(object item)
    {
        if (Items.IndexOf(item) is >= 0 and var index)
            FocusAt(index);
    }

    public void ShowItem(object item) => Panel?.Show(Items.IndexOf(item));

    /// <summary>Selects what was selected in the other view.</summary>
    public void Select(IEnumerable<object> items) => SetSelectedItems(items);

    private void FocusAt(int index)
    {
        _at = index;
        Panel?.Show(index);
        UpdateLayout();
        if (ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item)
            item.Focus();
        else
            Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var at = e.OriginalSource is ListBoxItem focused ? ItemContainerGenerator.IndexFromContainer(focused) : _at >= 0 && _at < Items.Count ? _at : SelectedIndex;
        if (Panel is null || (Keyboard.Modifiers & ModifierKeys.Alt) != 0 || Target(e.Key, at) is not { } target)
        {
            base.OnKeyDown(e);
            return;
        }
        e.Handled = true;
        var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            var anchor = AnchorItem is { } start ? Math.Max(0, Items.IndexOf(start)) : Math.Max(0, SelectedIndex);
            var (from, to) = (Math.Min(anchor, target), Math.Max(anchor, target));
            SetSelectedItems(Enumerable.Range(from, to - from + 1).Select(i => Items[i]));
            FocusAt(target);
            return;
        }
        if (!control)
            SelectedItem = Items[target];
        FocusAt(target);
        if (!control && ItemContainerGenerator.ContainerFromIndex(target) is not null)
            AnchorItem = Items[target];
    }

    /// <summary>The tile that a key goes to, or null when the key is for something else.</summary>
    private int? Target(Key key, int at)
    {
        var (last, columns) = (Items.Count - 1, Panel!.Columns);
        if (last < 0 || key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
            return null;
        if (at < 0)
            return key == Key.End ? last : 0;
        var page = columns * Panel.RowsOnPage;
        return key switch
        {
            Key.Left => Math.Max(0, at - 1),
            Key.Right => Math.Min(last, at + 1),
            Key.Up => at >= columns ? at - columns : at,
            // Also into a last row that is shorter.
            Key.Down => at / columns < last / columns ? Math.Min(last, at + columns) : at,
            Key.PageUp => at >= page ? at - page : at % columns,
            Key.PageDown => at + page <= last ? at + page : Math.Min(last, (last / columns * columns) + (at % columns)),
            Key.Home => 0,
            _ => last,
        };
    }
}

/// <summary>
/// Puts tiles of one size in rows that fill the width, and makes only those that are on the screen. WPF has no such panel.
/// It scrolls by itself, so the ScrollViewer around it must have CanContentScroll.
/// </summary>
internal sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    // As in the template of the tile: the space around a cover, and the two lines below it.
    private const double Smallest = 132;
    private const double Around = 14;
    private const double TextHeight = 42;

    private Size _tile = new(Smallest, 250);
    private Size _view;
    private double _offset;
    private int _count;
    private bool _told;
    private (int First, int End) _shown = (0, 0);

    /// <summary>Tells which tiles are on the screen, as places in the list: the first, and the one after the last.</summary>
    public event Action<int, int>? VisibleChanged;

    public int Columns { get; private set; } = 1;

    /// <summary>Whole ones, at least one.</summary>
    public int RowsOnPage => Math.Max(1, (int)(_view.Height / _tile.Height));

    private int Rows => (_count + Columns - 1) / Columns;

    /// <summary>Tells it again, for somebody who only now listens.</summary>
    public void Tell() => VisibleChanged?.Invoke(_shown.First, _shown.End);

    /// <summary>Scrolls as little as needed.</summary>
    public void Show(int index)
    {
        if (index < 0)
            return;
        var top = index / Columns * _tile.Height;
        if (top < _offset || _tile.Height > _view.Height)
            SetVerticalOffset(top);
        else if (top + _tile.Height > _offset + _view.Height)
            SetVerticalOffset(top + _tile.Height - _view.Height);
    }

    protected override void BringIndexIntoView(int index) => Show(index);

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move && args.ItemUICount > 0)
            RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
        _told = false;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Before the generator: it exists only after this.
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        var width = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height;

        var columns = Math.Max(1, (int)(width / Smallest));
        var tileWidth = Math.Floor(width / columns);
        var tile = new Size(tileWidth, Math.Round((Math.Max(20, tileWidth - Around) * 1.5) + Around + TextHeight));
        // The first tile stays the first when the width changes.
        var first = (int)(_offset / _tile.Height) * Columns;
        if (columns != Columns || tile != _tile)
            _offset = (first / columns * tile.Height) + (_offset % _tile.Height / _tile.Height * tile.Height);
        (Columns, _tile, _view) = (columns, tile, new Size(width, height));
        _count = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        _offset = Math.Clamp(_offset, 0, Math.Max(0, ExtentHeight - height));
        ScrollOwner?.InvalidateScrollInfo();

        var start = Math.Min(_count, (int)(_offset / tile.Height) * columns);
        var end = Math.Min(_count, (int)Math.Ceiling((_offset + height) / tile.Height) * columns);
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(position);
            if (index >= start && index < end)
                continue;
            // The keyboard must not get lost with the tile.
            if (children[i].IsKeyboardFocusWithin)
                ItemsControl.GetItemsOwner(this)?.Focus();
            if (index >= 0)
                ((IRecyclingItemContainerGenerator)generator).Recycle(position, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (end > start)
        {
            var position = generator.GeneratorPositionFromIndex(start);
            var at = position.Offset == 0 ? position.Index : position.Index + 1;
            using (generator.StartAt(position, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
            {
                for (var index = start; index < end; index++, at++)
                {
                    var child = (UIElement)generator.GenerateNext(out _);
                    // A new one, or one that was used for another tile before.
                    if (at >= children.Count || children[at] != child)
                    {
                        if (at >= children.Count)
                            AddInternalChild(child);
                        else
                            InsertInternalChild(at, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(tile);
                }
            }
        }
        if (!_told || _shown != (start, end))
        {
            (_shown, _told) = ((start, end), true);
            // Not in the middle of the layout.
            Dispatcher.InvokeAsync(() => VisibleChanged?.Invoke(_shown.First, _shown.End), DispatcherPriority.Loaded);
        }
        return new Size(width, Math.Min(height, ExtentHeight));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= 0)
                InternalChildren[i].Arrange(new Rect(new Point(index % Columns * _tile.Width, (index / Columns * _tile.Height) - _offset), _tile));
        }
        return finalSize;
    }

    // ----------------------------------------------------------------------- //
    // Scrolling

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentHeight => Rows * _tile.Height;
    public double ExtentWidth => _view.Width;
    public double ViewportHeight => _view.Height;
    public double ViewportWidth => _view.Width;
    public double VerticalOffset => _offset;
    public double HorizontalOffset => 0;

    public void SetVerticalOffset(double offset)
    {
        offset = double.IsNaN(offset) ? 0 : Math.Clamp(Math.Round(offset), 0, Math.Max(0, ExtentHeight - _view.Height));
        if (offset == _offset)
            return;
        _offset = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    private const double Line = 40;

    public void LineUp() => SetVerticalOffset(_offset - Line);
    public void LineDown() => SetVerticalOffset(_offset + Line);
    public void PageUp() => SetVerticalOffset(_offset - _view.Height);
    public void PageDown() => SetVerticalOffset(_offset + _view.Height);
    public void MouseWheelUp() => SetVerticalOffset(_offset - Wheel);
    public void MouseWheelDown() => SetVerticalOffset(_offset + Wheel);
    private double Wheel => SystemParameters.WheelScrollLines < 0 ? _view.Height : Line * SystemParameters.WheelScrollLines;

    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (InternalChildren[i] == visual || InternalChildren[i].IsAncestorOf(visual))
            {
                Show(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)));
                break;
            }
        }
        return rectangle;
    }
}

/// <summary>Pictures from the bytes of their files.</summary>
internal static class Pictures
{
    // The widest cover in the thumbnail view, for a window of usual size.
    private const double ThumbnailWidth = 210;

    /// <summary>Of the screen that the window is on: 2 at 200%.</summary>
    public static double Scale { get; set; } = 1;

    /// <summary>One that is not much larger than it is shown. It does not hold on to the file.</summary>
    public static ImageSource? Thumbnail(byte[] file)
    {
        if (Decode(file, (int)(ThumbnailWidth * Scale)) is not { } image)
            return null;
        var copy = new WriteableBitmap(image);
        copy.Freeze();
        return copy;
    }

    /// <summary>Null when it is no picture. A narrower one keeps its size.</summary>
    public static BitmapSource? Decode(byte[] file, int widest)
    {
        try
        {
            var width = BitmapFrame.Create(new MemoryStream(file), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(file);
            if (width > widest)
                image.DecodePixelWidth = widest;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or FormatException or ArgumentException or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
